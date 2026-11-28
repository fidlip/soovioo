using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Soovioo.Api.Audit;
using Soovioo.Api.Auth;
using Soovioo.Api.Data;
using Soovioo.Api.People;

namespace Soovioo.Api.Support;

/// <summary>Support mode across origins. The school's entry page posts the
/// support's signed entry (<see cref="SupportKeys.EnterAsync"/>) for a support
/// access token plus a <c>soovioo_support</c> cookie, which
/// <see cref="AuthController.Refresh"/> honours for that school only — so a
/// reload stays in support mode and a session of the school's own on that
/// browser (<c>soovioo_refresh</c>) is never touched.</summary>
public class SupportSessionService(
    AppDbContext db, JwtTokenFactory tokens, IOptions<AuthCookieOptions> cookieOptions, TimeProvider clock)
{
    public const string CookieName = "soovioo_support";
    private const string CookiePath = "/api";
    public static readonly TimeSpan SessionLength = TimeSpan.FromHours(2);

    /// <summary>Starts the session (saved).</summary>
    public async Task StartAsync(SupportSession session)
    {
        var now = clock.GetUtcNow();
        session.StartedAt = now;
        session.ExpiresAt = now + SessionLength;
        session.DisconnectedAt = now;
        db.SupportSessions.Add(session);
        await db.SaveChangesAsync();
    }

    /// <summary>The started session's login on the school's page: its token and the
    /// <c>soovioo_support</c> cookie that keeps it over reloads.</summary>
    public async Task<LoginResponse?> BeginAsync(HttpContext http, SupportSession session)
    {
        // Anonymous request — the audit log learns whose entry it is here.
        var audit = AuditContext.Of(http);
        audit.SchoolId = session.SchoolId;
        audit.UserId = session.CarrierUserId;
        audit.SupportSessionId = session.Id;
        audit.SupportBy = session.OperatorName;

        var secret = NewSecret();
        session.RefreshSecretHash = Hash(secret);
        await db.SaveChangesAsync();
        http.Response.Cookies.Append(CookieName, secret, CookieOptionsFor(session.ExpiresAt));
        await db.Entry(session).Reference(s => s.School).LoadAsync();
        // Not in any school: the reference's load would go through the users' school filter.
        session.CarrierUser ??= await db.Users.IgnoreQueryFilters().FirstAsync(u => u.Id == session.CarrierUserId);
        return await RespondAsync(session);
    }

    /// <summary>A fresh support token when the request carries a live
    /// support cookie for <paramref name="schoolSlug"/>; null otherwise (the
    /// caller then falls back to the normal session). A page in support
    /// mode names its session (<paramref name="sessionId"/>) — the cookie
    /// of another one, entered since in the same browser, doesn't continue it.</summary>
    public async Task<LoginResponse?> RefreshAsync(HttpRequest request, string? schoolSlug, int? sessionId = null)
    {
        if (string.IsNullOrEmpty(schoolSlug)
            || !request.Cookies.TryGetValue(CookieName, out var secret) || string.IsNullOrEmpty(secret)
            || !request.Headers.ContainsKey(AuthSessionService.CsrfHeaderName))
        {
            return null;
        }
        var hash = Hash(secret);
        var now = clock.GetUtcNow();
        var session = await db.SupportSessions.IgnoreQueryFilters()
            .Include(s => s.School).Include(s => s.CarrierUser)
            .FirstOrDefaultAsync(s => s.RefreshSecretHash == hash);
        return session is { EndedAt: null, CarrierUser: not null, School: not null }
               && session.ExpiresAt > now && session.School.Slug == schoolSlug
               && (sessionId is null || session.Id == sessionId)
            ? await RespondAsync(session)
            : null;
    }

    /// <summary>A support cookie came along — on a school's page, its
    /// support session was there, whether it still runs or not.</summary>
    public static bool CarriesCookie(HttpRequest request) =>
        request.Cookies.TryGetValue(CookieName, out var secret) && !string.IsNullOrEmpty(secret);

    public void ClearCookie(HttpContext http) =>
        http.Response.Cookies.Delete(CookieName, CookieOptionsFor(null));

    /// <summary>A new token of the session as it is now — after switching
    /// whom it is in the school as (<see cref="SetAsAsync"/>).</summary>
    public async Task<LoginResponse?> TokenAsync(int sessionId)
    {
        var session = await db.SupportSessions.IgnoreQueryFilters()
            .Include(s => s.School).Include(s => s.CarrierUser)
            .FirstAsync(s => s.Id == sessionId);
        return await RespondAsync(session);
    }

    /// <summary>Makes the session be in the school as <paramref name="userId"/>
    /// in <paramref name="roleId"/> (none: the role they're in, else their
    /// first one) — or as the school's admin without a user. Doesn't save;
    /// the error text when it isn't allowed.</summary>
    public async Task<string?> SetAsAsync(SupportSession session, int? userId, int? roleId)
    {
        if (userId is null)
        {
            if (!SupportAsPolicy.AllowsAdmin(await SchoolOfAsync(session)))
            {
                return SupportAsPolicy.AdminRefused;
            }
            session.AsUserId = null;
            session.AsRoleId = null;
            session.AsName = null;
            return null;
        }
        var (user, roles) = await AsUserAsync(session, userId.Value);
        if (user is null)
        {
            return "Uživatel ve škole není.";
        }
        if (roles.Count == 0)
        {
            return "Jako tento uživatel škola vstup podpory nepovoluje.";
        }
        var role = roleId is null
            ? roles.FirstOrDefault(r => r.Id == user.ActiveRoleId) ?? roles[0]
            : roles.FirstOrDefault(r => r.Id == roleId);
        if (role is null)
        {
            return "Tuto roli uživatel nemá.";
        }
        session.AsUserId = user.Id;
        session.AsRoleId = role.Id;
        session.AsName = SupportAsPolicy.Label(role.Name, PersonNames.Display(user));
        return null;
    }

    /// <summary>The school's user with their roles in the token's order —
    /// none when the school and the session's ticket don't let the support be them.</summary>
    private async Task<(User? User, List<Role> Roles)> AsUserAsync(SupportSession session, int userId)
    {
        var user = await db.Users.IgnoreQueryFilters()
            .Include(u => u.Person).Include(u => u.Roles)
            .FirstOrDefaultAsync(u => u.Id == userId && u.SchoolId == session.SchoolId
                                      && u.DeactivatedAt == null && u.ErasedAt == null);
        if (user is null)
        {
            return (null, []);
        }
        var school = await SchoolOfAsync(session);
        return (user, !SupportAsPolicy.Allows(school, session, user.Id) ? [] : user.Roles
            .OrderBy(r => r.BuiltIn is null).ThenBy(r => r.BuiltIn).ThenBy(r => r.Name)
            .ToList());
    }

    private async Task<Evidence.School> SchoolOfAsync(SupportSession session) =>
        session.School ?? await db.Schools.IgnoreQueryFilters().FirstAsync(s => s.Id == session.SchoolId);

    /// <summary>Null when the session may be neither whom it was nor the
    /// admin any more.</summary>
    private async Task<LoginResponse?> RespondAsync(SupportSession session)
    {
        if (session.AsUserId is { } asUserId)
        {
            var (user, roles) = await AsUserAsync(session, asUserId);
            if (user is not null && roles.FirstOrDefault(r => r.Id == session.AsRoleId) is { } role)
            {
                var (asToken, _) = tokens.CreateSupportToken(
                    session.CarrierUser!, session.School!, role,
                    await PermissionAccess.EffectivePermissionsAsync(db, role.Id), session.Id, session.ExpiresAt,
                    user, roles, session.AsName, session.OperatorName);
                return new LoginResponse(
                    asToken, user.Username, role.Kind.ToString(), session.School!.Name, session.School.Slug);
            }
            // Not allowed any more (or gone) — back to the admin, if allowed.
            if (await SetAsAsync(session, null, null) is not null)
            {
                return null;
            }
            await db.SaveChangesAsync();
        }
        else if (!SupportAsPolicy.AllowsAdmin(await SchoolOfAsync(session)))
        {
            return null;
        }
        var adminRole = await db.Roles.IgnoreQueryFilters()
            .FirstAsync(r => r.SchoolId == session.SchoolId && r.BuiltIn == UserRole.Admin);
        var (token, _) = tokens.CreateSupportToken(
            session.CarrierUser!, session.School!, adminRole,
            await PermissionAccess.EffectivePermissionsAsync(db, adminRole.Id), session.Id, session.ExpiresAt,
            byName: session.OperatorName);
        return new LoginResponse(
            token, session.CarrierUser!.Username, nameof(RoleKind.Staff), session.School!.Name, session.School.Slug);
    }

    private CookieOptions CookieOptionsFor(DateTimeOffset? expires) => new()
    {
        HttpOnly = true,
        Secure = cookieOptions.Value.Secure,
        SameSite = SameSiteMode.Strict,
        Path = CookiePath,
        Expires = expires,
        IsEssential = true,
    };

    private static string NewSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
