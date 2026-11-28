using System.Net.Mail;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Soovioo.Api.Auth;
using Soovioo.Api.Data;
using Soovioo.Api.Evidence;
using Soovioo.Api.Notifications;
using Soovioo.Api.People;

namespace Soovioo.Api.Backoffice;

/// <summary>The backoffice's commands that found a school and get its admin
/// back in. The operator
/// checks that the school asked for it; here they're carried out.</summary>
public class SchoolCommands(AppDbContext db, UserInvitations invitations, Notifier notifier)
{
    public const string Create = "CreateSchool";
    public const string InviteAdmin = "InviteSchoolAdmin";
    public const string PasswordReset = "SendPasswordReset";

    private const int MaxNameLength = 300;

    /// <summary><c>{ name, type?, slug?, izo?, redIzo?, admin: { email, firstName?, lastName } }</c> →
    /// <c>{ schoolId, slug, adminUserId, invite }</c>. The backoffice sends it
    /// to a cloud instance only. Without a slug it's made of the name. The admin has no password, their
    /// e-mail is their username, and they get an invitation; the school's
    /// setup wizard opens on their first login.</summary>
    /// <param name="adminUsername">Only from the command line (<see cref="SchoolCli"/>).</param>
    /// <param name="adminPassword">Only from the command line: the admin's password
    /// instead of an invitation.</param>
    public async Task<CommandAnswer> CreateAsync(JsonElement payload, string? adminUsername = null, string? adminPassword = null)
    {
        var name = Text(payload, "name");
        if (name is null || name.Length > MaxNameLength)
        {
            return CommandAnswer.Refused("Vyplňte název školy (nejvýš 300 znaků).");
        }
        var type = SchoolType.Elementary;
        if (Text(payload, "type") is { } typeText && !Enum.TryParse(typeText, out type))
        {
            return CommandAnswer.Refused($"Neznámý druh školy {typeText}.");
        }
        var izo = Text(payload, "izo");
        var redIzo = Text(payload, "redIzo");
        if (!IsMatrikaId(izo) || !IsMatrikaId(redIzo))
        {
            return CommandAnswer.Refused("IZO a RED_IZO jsou 9 číslic, nebo prázdné.");
        }
        if (!payload.TryGetProperty("admin", out var adminPayload) || Admin(adminPayload) is not { } admin)
        {
            return CommandAnswer.Refused("Vyplňte platný e-mail a příjmení admina školy.");
        }

        string slug;
        if (Text(payload, "slug") is { } wanted)
        {
            wanted = wanted.ToLowerInvariant();
            if (!SchoolSlugs.IsValid(wanted))
            {
                return CommandAnswer.Refused(SchoolSlugs.InvalidMessage);
            }
            if (SchoolSlugs.IsReserved(wanted))
            {
                return CommandAnswer.Refused(SchoolSlugs.ReservedMessage);
            }
            if (await db.Schools.AnyAsync(s => s.Slug == wanted))
            {
                return CommandAnswer.Refused($"Adresa školy „{wanted}“ už je obsazená.");
            }
            slug = wanted;
        }
        else
        {
            slug = await FreeSlugAsync(SchoolSlugs.FromName(name));
        }

        var school = new School { Name = name, Slug = slug, Type = type, Izo = izo, RedIzo = redIzo };
        RoleSeeder.AddMissing(school);
        db.Schools.Add(school);
        await db.SaveChangesAsync();

        var adminRole = school.Roles.Single(r => r.BuiltIn == UserRole.Admin);
        var user = NewUser(school.Id, admin, adminRole);
        if (adminUsername is not null)
        {
            user.Username = adminUsername;
        }
        if (adminPassword is not null)
        {
            user.PasswordHash = new Microsoft.AspNetCore.Identity.PasswordHasher<User>().HashPassword(user, adminPassword);
            await db.SaveChangesAsync();
            return CommandAnswer.Ok(new { schoolId = school.Id, slug, adminUserId = user.Id, invite = (string?)null });
        }
        await db.SaveChangesAsync();
        var invite = await invitations.TrySendAsync(user, school);
        return CommandAnswer.Ok(new { schoolId = school.Id, slug, adminUserId = user.Id, invite = invite.ToString() });
    }

    /// <summary><c>{ schoolId, email, firstName?, lastName }</c> → <c>{ userId, created, invite }</c>.
    /// The school's account with this e-mail gets the Admin role (and a
    /// notification about it), its password stays; without one a new admin
    /// with an invitation.</summary>
    public async Task<CommandAnswer> InviteAdminAsync(JsonElement payload)
    {
        var schoolId = payload.GetProperty("schoolId").GetInt32();
        var school = await db.Schools.IgnoreQueryFilters().Include(s => s.Roles).FirstOrDefaultAsync(s => s.Id == schoolId);
        if (school is null)
        {
            return CommandAnswer.Refused($"Škola {schoolId} neexistuje.");
        }
        if (Admin(payload) is not { } admin)
        {
            return CommandAnswer.Refused("Vyplňte platný e-mail a příjmení admina školy.");
        }
        var adminRole = school.Roles.Single(r => r.BuiltIn == UserRole.Admin);
        var existing = await AccountWithEmailAsync(schoolId, admin.Email);
        if (existing is not null)
        {
            if (!existing.HasBuiltIn(UserRole.Admin))
            {
                var before = existing.Roles.ToList();
                existing.Roles.Add(adminRole);
                await notifier.RolesChangedAsync(schoolId, existing.Id, before, existing.Roles);
                await db.SaveChangesAsync();
            }
            return CommandAnswer.Ok(new { userId = existing.Id, created = false, invite = (string?)null });
        }
        if (await db.Users.IgnoreQueryFilters().AnyAsync(u => u.SchoolId == schoolId && u.Username == admin.Email))
        {
            return CommandAnswer.Refused($"Ve škole už je účet s přihlašovacím jménem {admin.Email}, ale s jiným e-mailem.");
        }
        var user = NewUser(schoolId, admin, adminRole);
        await db.SaveChangesAsync();
        var invite = await invitations.TrySendAsync(user, school);
        return CommandAnswer.Ok(new { userId = user.Id, created = true, invite = invite.ToString() });
    }

    /// <summary><c>{ schoolId, email }</c> → <c>{ userId, invite }</c>: the
    /// school's account with this e-mail gets a link to set a new password;
    /// the old one works until it's used.</summary>
    public async Task<CommandAnswer> SendPasswordResetAsync(JsonElement payload)
    {
        var schoolId = payload.GetProperty("schoolId").GetInt32();
        var school = await db.Schools.FirstOrDefaultAsync(s => s.Id == schoolId);
        if (school is null)
        {
            return CommandAnswer.Refused($"Škola {schoolId} neexistuje.");
        }
        var email = Email(Text(payload, "email"));
        if (email is null)
        {
            return CommandAnswer.Refused("Vyplňte platný e-mail.");
        }
        var user = await AccountWithEmailAsync(schoolId, email);
        if (user is null)
        {
            return CommandAnswer.Refused($"Ve škole není aktivní účet s e-mailem {email}.");
        }
        if (!invitations.Configured)
        {
            return CommandAnswer.Refused("E-mailové odkazy nejsou na instanci nakonfigurované.");
        }
        var invite = await invitations.TrySendAsync(user, school, InvitationKind.PasswordReset);
        return invite == InviteOutcome.Sent
            ? CommandAnswer.Ok(new { userId = user.Id, invite = invite.ToString() })
            : CommandAnswer.Refused("E-mail s odkazem se nepodařilo odeslat.");
    }

    private User NewUser(int schoolId, AdminData admin, Role adminRole)
    {
        // No password: the empty hash never verifies, the invitation is the way in.
        var user = new User
        {
            Username = admin.Email,
            PasswordHash = string.Empty,
            Roles = [adminRole],
            ActiveRole = adminRole,
            SchoolId = schoolId,
        };
        db.Users.Add(user);
        db.Persons.Add(new Person
        {
            User = user, SchoolId = schoolId, FirstName = admin.FirstName, LastName = admin.LastName, Email = admin.Email,
        });
        return user;
    }

    private Task<User?> AccountWithEmailAsync(int schoolId, string email) =>
        db.Users.IgnoreQueryFilters().Include(u => u.Person)
            .Where(u => u.SchoolId == schoolId && u.DeactivatedAt == null && u.ErasedAt == null
                && u.Person!.Email != null && u.Person.Email.ToLower() == email)
            .OrderBy(u => u.Id)
            .FirstOrDefaultAsync();

    private async Task<string> FreeSlugAsync(string slug)
    {
        var candidate = SchoolSlugs.IsReserved(slug) ? $"{slug}-skola" : slug;
        for (var n = 2; await db.Schools.AnyAsync(s => s.Slug == candidate); n++)
        {
            candidate = $"{slug}-{n}";
        }
        return candidate;
    }

    private sealed record AdminData(string Email, string FirstName, string LastName);

    private static AdminData? Admin(JsonElement payload)
    {
        var email = Email(Text(payload, "email"));
        var lastName = Text(payload, "lastName");
        return email is null || lastName is null ? null : new AdminData(email, Text(payload, "firstName") ?? "", lastName);
    }

    private static string? Email(string? value) =>
        value is not null && value.Length <= 254 && MailAddress.TryCreate(value, out var address) && address.Address == value
            ? value.ToLowerInvariant()
            : null;

    private static string? Text(JsonElement payload, string name) =>
        payload.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString()?.Trim() is { Length: > 0 } text
            ? text
            : null;

    private static bool IsMatrikaId(string? value) => value is null || (value.Length == 9 && value.All(char.IsAsciiDigit));
}
