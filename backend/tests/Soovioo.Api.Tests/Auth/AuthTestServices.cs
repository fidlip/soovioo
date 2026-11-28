using Microsoft.Extensions.Options;
using Soovioo.Api.Auth;
using Soovioo.Api.Data;

namespace Soovioo.Api.Tests.Auth;

/// <summary>Settable clock for refresh-token expiry/grace tests.</summary>
internal class FakeClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

internal static class AuthTestServices
{
    public static readonly JwtTokenFactory TokenFactory = new(Options.Create(
        new JwtOptions { SigningKey = "test-signing-key-at-least-32-chars-long", Issuer = "soovioo-tests", Audience = "soovioo-tests" }));

    public static RefreshTokenService RefreshTokens(AppDbContext db, TimeProvider? clock = null) =>
        new(db, clock ?? TimeProvider.System);

    public static AuthSessionService Sessions(AppDbContext db, TimeProvider? clock = null) =>
        new(db, TokenFactory, RefreshTokens(db, clock), Options.Create(new AuthCookieOptions()));

    public static Soovioo.Api.Support.SupportSessionService SupportSessions(AppDbContext db, TimeProvider? clock = null) =>
        new(db, TokenFactory, Options.Create(new AuthCookieOptions()), clock ?? TimeProvider.System);

    /// <summary>On a connected instance whose school pages are http://localhost:4200/{slug}.</summary>
    public static Soovioo.Api.Support.SupportKeys SupportKeys(
        AppDbContext db, TimeProvider? clock = null, Soovioo.Api.Backoffice.IBackofficeClient? backoffice = null) =>
        new(db, backoffice ?? new Soovioo.Api.Tests.Backoffice.FakeBackoffice(), SupportSessions(db, clock),
            Options.Create(new Soovioo.Api.Support.SupportOptions()),
            Options.Create(new AppLinkOptions { PathBasedTenant = true, FrontendBaseUrl = "http://localhost:4200" }),
            clock ?? TimeProvider.System);

    public static UserInvitations Invitations(
        AppDbContext db, Soovioo.Api.Email.IEmailSender? emailSender = null, AppLinkOptions? linkOptions = null, TimeProvider? clock = null) =>
        new(db, emailSender ?? new FakeEmailSender(), Options.Create(linkOptions ?? new AppLinkOptions()), clock ?? TimeProvider.System,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<UserInvitations>.Instance);

    public static UsersController Users(AppDbContext db, int schoolId, System.Security.Claims.ClaimsPrincipal user, TimeProvider? clock = null) =>
        new(db, new FakeCurrentSchoolContext(schoolId), Invitations(db, clock: clock),
            new Soovioo.Api.Notifications.Notifier(db, clock ?? TimeProvider.System), RefreshTokens(db, clock))
        {
            ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext
            {
                HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext { User = user },
            },
        };
}
