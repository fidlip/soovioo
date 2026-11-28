using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Soovioo.Api.Auth;
using Soovioo.Api.Data;
using Soovioo.Api.Evidence;
using Soovioo.Api.Support;
using Soovioo.Api.Tests.Auth;

namespace Soovioo.Api.Tests.Support;

public class SupportControllerTests
{
    private static AppDbContext NewDb() =>
        new(
            new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            new FakeCurrentSchoolContext(null));

    private static SupportSessionService Sessions(AppDbContext db) => AuthTestServices.SupportSessions(db);

    /// <summary>A support session started for a ticket, as entering it does.</summary>
    private static async Task<SupportSession> EnterAsync(AppDbContext db, User carrier, School school)
    {
        var session = new SupportSession
        {
            CarrierUserId = carrier.Id, OperatorName = "Jana Operátorka", SchoolId = school.Id,
            School = school, TicketId = 3, TicketTitle = "Rozvrh",
        };
        await Sessions(db).StartAsync(session);
        return session;
    }

    private static async Task<User> CarrierAsync(AppDbContext db)
    {
        var user = new User { Username = SupportCarrier.Username, PasswordHash = "", SchoolId = null };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    [Fact]
    public async Task EnteringGivesAnAdminTokenAndTheCookieRefreshesOnlyThatSchool()
    {
        using var db = NewDb();
        var carrier = await CarrierAsync(db);
        var school = new School
        {
            Name = "ZŠ Test", Slug = "test", SupportAccess = SupportAccess.Always, SupportAs = SupportAsScope.Admin,
        };
        RoleSeeder.AddMissing(school);
        db.Schools.Add(school);
        await db.SaveChangesAsync();

        var session = await EnterAsync(db, carrier, school);

        // On the school's page — anonymous there.
        var http = new DefaultHttpContext();
        var login = await Sessions(db).BeginAsync(http, session);
        Assert.NotNull(login);
        var redeemAudit = Soovioo.Api.Audit.AuditContext.Of(http);
        Assert.Equal(school.Id, redeemAudit.SchoolId);
        Assert.Equal(carrier.Id, redeemAudit.UserId);
        Assert.Equal("Jana Operátorka", redeemAudit.SupportBy);
        var claims = new JwtSecurityTokenHandler().ReadJwtToken(login!.Token).Claims.ToList();
        Assert.Contains(claims, c => c.Type == ClaimTypes.Role && c.Value == "Staff");
        Assert.Contains(claims, c => c.Type == "roleName" && c.Value == "Admin");
        Assert.Contains(claims, c => c.Type == "perms" && c.Value.Contains("Administration:School"));
        Assert.Contains(claims, c => c.Type == "schoolId" && c.Value == school.Id.ToString());
        Assert.Contains(claims, c => c.Type == SupportClaims.By && c.Value == "Jana Operátorka");
        var setCookie = http.Response.Headers.SetCookie.ToString();
        Assert.StartsWith(SupportSessionService.CookieName + "=", setCookie);
        var secret = setCookie.Split(';')[0].Split('=')[1];


        HttpRequest RefreshRequest()
        {
            var request = new DefaultHttpContext().Request;
            request.Headers.Cookie = $"{SupportSessionService.CookieName}={secret}";
            request.Headers[AuthSessionService.CsrfHeaderName] = "1";
            return request;
        }
        Assert.NotNull(await Sessions(db).RefreshAsync(RefreshRequest(), "test"));
        Assert.Null(await Sessions(db).RefreshAsync(RefreshRequest(), "jina-skola"));
        Assert.Null(await Sessions(db).RefreshAsync(RefreshRequest(), null));
        // A page goes on only as the session it is in.
        var sessionId = db.SupportSessions.IgnoreQueryFilters().Single().Id;
        Assert.NotNull(await Sessions(db).RefreshAsync(RefreshRequest(), "test", sessionId));
        Assert.Null(await Sessions(db).RefreshAsync(RefreshRequest(), "test", sessionId + 1));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]   // the school's agendas stay open
    [InlineData(false, true, false)]   // a real account
    public void SupportModeDoesNotReachOwnAccountEndpoints(bool supportMode, bool ownAccount, bool refused)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, "1"), new(ClaimTypes.Role, "Staff") };
        if (supportMode)
        {
            claims.Add(new Claim(SupportClaims.SessionId, "7"));
        }
        var metadata = new List<object> { new Microsoft.AspNetCore.Authorization.AuthorizeAttribute() };
        if (ownAccount)
        {
            metadata.Add(new OwnAccountAttribute());
        }
        var context = new Microsoft.AspNetCore.Mvc.Filters.AuthorizationFilterContext(
            new Microsoft.AspNetCore.Mvc.ActionContext(
                new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")) },
                new Microsoft.AspNetCore.Routing.RouteData(),
                new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor { EndpointMetadata = metadata }),
            []);

        new SupportModeScopeFilter().OnAuthorization(context);

        Assert.Equal(refused, context.Result is ObjectResult { StatusCode: StatusCodes.Status403Forbidden });
    }
}
