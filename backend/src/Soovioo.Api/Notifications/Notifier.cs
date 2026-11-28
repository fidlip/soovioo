using Microsoft.EntityFrameworkCore;
using Soovioo.Api.Auth;
using Soovioo.Api.Data;
using Soovioo.Api.Messaging;
using Soovioo.Api.People;

namespace Soovioo.Api.Notifications;

public record NotificationDraft(
    int UserId, NotificationType Type, string Title, string? Body, string Page,
    int? TargetId = null, int? StudentId = null);

/// <summary>Where the agendas send what's new. Adds the notifications;
/// the caller saves. Leaves out deactivated accounts and the kinds a user
/// switched off under the bell, in the e-mail and for push; an unread notification about the same thing is updated
/// instead of adding another one (and pushed again). A deleted thing takes
/// its notifications along (a database trigger, see the migration
/// NotificationsOfDeletedThings).</summary>
public class Notifier(AppDbContext db, TimeProvider clock)
{
    public const int PreviewLength = 140;

    public Task NotifyAsync(
        int schoolId, IEnumerable<int> userIds, NotificationType type, string title, string? body, string page,
        int? targetId = null, int? studentId = null, int? exceptUserId = null) =>
        AddAsync(schoolId, userIds
            .Where(id => id != exceptUserId)
            .Select(id => new NotificationDraft(id, type, title, body, page, targetId, studentId))
            .ToList());

    /// <summary>The pupil's own account and their parents', per pupil.</summary>
    public async Task<Dictionary<int, List<int>>> FamiliesAsync(IEnumerable<int> studentIds)
    {
        var ids = studentIds.Distinct().ToList();
        var parents = await db.ParentStudents
            .Where(ps => ids.Contains(ps.StudentId))
            .ParentAccountLinks()
            .Select(l => new { l.StudentId, l.UserId })
            .ToListAsync();
        var own = await db.Students
            .Where(s => ids.Contains(s.Id) && s.Person!.UserId != null)
            .Select(s => new { StudentId = s.Id, UserId = s.Person!.UserId!.Value })
            .ToListAsync();
        return parents.Concat(own)
            .GroupBy(x => x.StudentId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.UserId).Distinct().ToList());
    }

    /// <summary>The pupil's name as each of <paramref name="recipientIds"/>
    /// reads it in a notification (<see cref="NameLabels"/>).</summary>
    public Task<Dictionary<int, string>> StudentNamesAsync(int studentId, IEnumerable<int> recipientIds) =>
        new NameLabels(db).StudentNameForAsync(studentId, recipientIds);

    /// <summary>See <see cref="NameLabels.FamilyNamesAsync"/>.</summary>
    public Task<Func<int, int, string?>> FamilyNamesAsync(IEnumerable<int> studentIds) =>
        new NameLabels(db).FamilyNamesAsync(studentIds);

    public async Task<List<int>> FamilyAsync(int studentId) =>
        (await FamiliesAsync([studentId])).GetValueOrDefault(studentId) ?? [];

    /// <summary>The newest message of each conversation, to everyone in it
    /// but its sender. Call after saving — it needs the ids.</summary>
    public async Task MessagesAsync(IEnumerable<Conversation> conversations)
    {
        var drafts = new List<NotificationDraft>();
        var schoolId = 0;
        var labels = new NameLabels(db);
        foreach (var conversation in conversations)
        {
            var message = conversation.Messages.MaxBy(m => m.SentAt);
            if (message is null)
            {
                continue;
            }
            schoolId = conversation.SchoolId;
            var recipients = conversation.Participants.Where(p => p.UserId != message.SenderUserId).Select(p => p.UserId).ToList();
            var sender = message.SenderUserId is { } senderId
                ? await labels.UserNameForAsync(senderId, message.SenderName, recipients)
                : [];
            drafts.AddRange(recipients
                .Select(userId => new NotificationDraft(
                    userId, NotificationType.Message, $"Nová zpráva: {conversation.Subject}",
                    Preview($"{sender.GetValueOrDefault(userId, message.SenderName)}: {message.Body}"), "messages", conversation.Id,
                    conversation.StudentId)));
        }
        await AddAsync(schoolId, drafts);
    }

    /// <summary>The thing changed: whoever no longer sees it (outside
    /// <paramref name="audience"/>) loses its notifications of these kinds,
    /// read or not, and the drafts replace the others' — one new notification
    /// each, unread, on top, pushed and e-mailed again. A draft for someone
    /// who had none gets <paramref name="newTitle"/> instead of its own.</summary>
    public async Task ChangedAsync(
        int schoolId, int targetId, IReadOnlyCollection<NotificationType> types, IReadOnlyCollection<int> audience,
        IReadOnlyCollection<NotificationDraft> drafts, string newTitle)
    {
        var existing = await db.Notifications.IgnoreQueryFilters()
            .Where(n => n.SchoolId == schoolId && n.TargetId == targetId && types.Contains(n.Type))
            .ToListAsync();
        var told = existing.Select(n => n.UserId).ToHashSet();
        var drafted = drafts.Select(d => d.UserId).ToHashSet();
        db.Notifications.RemoveRange(existing.Where(n => !audience.Contains(n.UserId) || drafted.Contains(n.UserId)));
        await AddAsync(schoolId,
            drafts.Select(d => told.Contains(d.UserId) ? d : d with { Title = newTitle }).ToList(),
            mergeUnread: false);
    }

    /// <summary>The user's roles changed: which ones they got and lost.
    /// Nothing when the set stayed the same.</summary>
    public Task RolesChangedAsync(int schoolId, int userId, IEnumerable<Role> before, IEnumerable<Role> after)
    {
        var was = before.Select(r => r.Id).ToHashSet();
        var now = after.Select(r => r.Id).ToHashSet();
        var added = after.Where(r => !was.Contains(r.Id)).Select(r => r.Name).ToList();
        var removed = before.Where(r => !now.Contains(r.Id)).Select(r => r.Name).ToList();
        if (added.Count == 0 && removed.Count == 0)
        {
            return Task.CompletedTask;
        }
        var parts = new List<string>();
        if (added.Count > 0)
        {
            parts.Add($"Nová role: {string.Join(", ", added)}.");
        }
        if (removed.Count > 0)
        {
            parts.Add($"Odebraná role: {string.Join(", ", removed)}.");
        }
        return AddAsync(schoolId,
            [new NotificationDraft(userId, NotificationType.RolesChanged, "Změna vašich rolí", string.Join(" ", parts), "home")],
            mergeUnread: false);
    }

    public Task AddAsync(int schoolId, IReadOnlyCollection<NotificationDraft> drafts) =>
        AddAsync(schoolId, drafts, mergeUnread: true);

    private async Task AddAsync(int schoolId, IReadOnlyCollection<NotificationDraft> drafts, bool mergeUnread)
    {
        if (drafts.Count == 0)
        {
            return;
        }
        var userIds = drafts.Select(d => d.UserId).Distinct().ToList();
        var users = (await db.Users.IgnoreQueryFilters()
                .Where(u => userIds.Contains(u.Id) && u.SchoolId == schoolId
                    && u.DeactivatedAt == null)
                .Select(u => new
                {
                    u.Id, u.MutedNotifications, u.MutedEmailNotifications, u.MutedPushNotifications,
                    HasEmail = u.Person!.Email != null,
                })
                .ToListAsync())
            .ToDictionary(u => u.Id);
        var linked = await db.LinkedWithAsync(users.Keys);
        var owners = linked.Values.SelectMany(ids => ids).Distinct().ToList();
        var deviceOwners = (await db.PushDevices.IgnoreQueryFilters()
                .Where(d => owners.Contains(d.UserId))
                .Select(d => d.UserId)
                .ToListAsync())
            .ToHashSet();
        var school = await db.Schools.IgnoreQueryFilters()
            .Where(s => s.Id == schoolId)
            .Select(s => new { s.ForcedEmailNotifications, s.IsDemo })
            .FirstOrDefaultAsync();
        var forced = school?.ForcedEmailNotifications ?? [];
        var wanted = drafts
            .Distinct()
            .Where(d => users.ContainsKey(d.UserId))
            .Select(d => (Draft: d, InApp: !users[d.UserId].MutedNotifications.Contains(d.Type),
                Email: users[d.UserId].HasEmail
                    && (forced.Contains(d.Type) || !users[d.UserId].MutedEmailNotifications.Contains(d.Type)),
                Push: school?.IsDemo == false && linked[d.UserId].Any(deviceOwners.Contains)
                    && !users[d.UserId].MutedPushNotifications.Contains(d.Type)))
            .Where(x => x.InApp || x.Email || x.Push)
            .ToList();
        if (wanted.Count == 0)
        {
            return;
        }

        var targets = wanted.Where(x => x.Draft.TargetId != null).Select(x => x.Draft.TargetId!.Value).Distinct().ToList();
        var types = wanted.Select(x => x.Draft.Type).Distinct().ToList();
        List<Notification> unread = targets.Count == 0 || !mergeUnread
            ? []
            : await db.Notifications.IgnoreQueryFilters()
                .Where(n => n.SchoolId == schoolId && n.ReadAt == null && n.TargetId != null
                    && targets.Contains(n.TargetId.Value) && types.Contains(n.Type) && userIds.Contains(n.UserId))
                .ToListAsync();

        var now = clock.GetUtcNow();
        foreach (var (draft, inApp, _, push) in wanted)
        {
            var notification = draft.TargetId is null
                ? null
                : unread.FirstOrDefault(n => n.UserId == draft.UserId && n.Type == draft.Type && n.TargetId == draft.TargetId
                    && (draft.Type is not (NotificationType.TimetableChange or NotificationType.Substitution) || n.StudentId == draft.StudentId));
            if (notification is null)
            {
                notification = new Notification
                {
                    SchoolId = schoolId,
                    UserId = draft.UserId,
                    Type = draft.Type,
                    Title = draft.Title,
                    Page = draft.Page,
                    TargetId = draft.TargetId,
                };
                db.Notifications.Add(notification);
                if (draft.TargetId is not null)
                {
                    unread.Add(notification);
                }
            }
            notification.Title = draft.Title;
            notification.Body = draft.Body;
            notification.StudentId = draft.StudentId;
            notification.InApp = inApp;
            notification.Push = push;
            notification.PushedAt = null;
            notification.CreatedAt = now;
        }
    }

    public static string Preview(string text)
    {
        var flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= PreviewLength ? flat : flat[..(PreviewLength - 1)].TrimEnd() + "…";
    }

}
