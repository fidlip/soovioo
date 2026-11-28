using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
using Soovioo.Api.Audit;
using Soovioo.Api.Auth;
using Soovioo.Api.Common;
using Soovioo.Api.Data;
using Soovioo.Api.People;

namespace Soovioo.Api.Support;

/// <summary>Support sessions — entering with the school's key, switching
/// whom it is, leaving.</summary>
[ApiController]
[AuditArea("Podpora")]
public class SupportController(
    AppDbContext db, SupportSessionService supportSessions, TimeProvider clock)
    : ControllerBase
{
    /// <summary>The support's entry signed with the ticket's key the school approved
    /// (<see cref="SupportKeys.EnterAsync"/>) → support access token + support cookie.
    /// Anonymous: on a school's page there's no session yet.</summary>
    [HttpPost("api/support-sessions/enter")]
    [AllowAnonymous]
    [AuditAction("Vstup do školy v režimu podpory")]
    public async Task<ActionResult<LoginResponse>> Enter(EnterSupportRequest request, [FromServices] SupportKeys keys)
    {
        var response = await keys.EnterAsync(HttpContext, request.Entry);
        return response is null ? BadRequest(SupportKeys.Invalid) : Ok(response);
    }

    public const int MaxResultLength = SupportTicketsController.MaxTextLength;

    public const string CurrentPath = "/api/support-sessions/current";

    /// <summary>Support mode asks now and then whether its session still
    /// runs — <see cref="SupportSessionGuardMiddleware"/> answers 401 when not.</summary>
    [HttpGet("api/support-sessions/current")]
    [Authorize]
    public IActionResult GetCurrentSession() =>
        User.HasClaim(c => c.Type == SupportClaims.SessionId) ? NoContent() : BadRequest("Nejste v režimu podpory.");

    /// <summary>Whom the support inside may switch to ("Vstoupit jako…")
    /// — as the school and the session's ticket allow.</summary>
    [HttpGet("api/support-sessions/current/users")]
    [Authorize]
    public async Task<ActionResult<IReadOnlyList<SupportAsUserDto>>> GetSessionUsers()
    {
        if (await CurrentSessionAsync() is not { } session)
        {
            return BadRequest("Nejste v režimu podpory.");
        }
        return await SupportAsPolicy.CandidatesAsync(db, session.School!, session);
    }

    /// <summary>Switches whom the support is in the school as — another
    /// user, another of the user's roles, or the admin (as the school
    /// allows, see <see cref="SupportAsPolicy"/>) — without
    /// leaving: the same session, a new token. The token held so far stops
    /// working (<see cref="SupportSessionGuardMiddleware"/>).</summary>
    [HttpPost("api/support-sessions/current/as")]
    [Authorize]
    [AuditAction("Podpora přepnula, za koho je ve škole")]
    public async Task<ActionResult<LoginResponse>> SwitchAs(SupportAsRequest request)
    {
        if (await CurrentSessionAsync() is not { } session)
        {
            return BadRequest("Nejste v režimu podpory.");
        }
        if (await supportSessions.SetAsAsync(session, request.UserId, request.RoleId) is { } notAllowed)
        {
            return BadRequest(notAllowed);
        }
        await db.SaveChangesAsync();
        AuditContext.Of(HttpContext).Description =
            $"Podpora je ve škole jako {session.AsName ?? "admin školy"}";
        return await supportSessions.TokenAsync(session.Id) is { } token ? Ok(token) : BadRequest();
    }

    private async Task<SupportSession?> CurrentSessionAsync() =>
        int.TryParse(User.FindFirstValue(SupportClaims.SessionId), out var sessionId)
            ? await db.SupportSessions.IgnoreQueryFilters()
                .Include(s => s.School)
                .FirstOrDefaultAsync(s => s.Id == sessionId)
            : null;

    /// <summary>"Opustit" — called with the support token itself, optionally
    /// with what was done (Markdown), which goes to the ticket's thread.</summary>
    [HttpPost("api/support-sessions/current/end")]
    [Authorize]
    [AuditAction("Ukončen režim podpory")]
    public async Task<IActionResult> EndCurrentSession(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] EndSupportSessionRequest? request = null)
    {
        var result = request?.Result?.Trim();
        if (result?.Length > MaxResultLength)
        {
            return this.FieldError("result", $"Nejvýš {MaxResultLength} znaků.");
        }
        if (!int.TryParse(User.FindFirstValue(SupportClaims.SessionId), out var sessionId))
        {
            return BadRequest("Nejste v režimu podpory.");
        }
        var session = await db.SupportSessions.FindAsync(sessionId);
        if (session is not null && session.EndedAt is null)
        {
            var now = clock.GetUtcNow();
            session.EndedAt = now;
            session.RefreshSecretHash = null;
            session.Result = string.IsNullOrEmpty(result) ? null : result;
            if (session.TicketId is { } ticketId)
            {
                db.SupportTicketEntries.Add(new SupportTicketEntry
                {
                    TicketId = ticketId,
                    SchoolId = session.SchoolId,
                    At = now,
                    Kind = SupportTicketEntryKind.Visit,
                    AuthorName = session.OperatorName,
                    Text = session.Result,
                    SessionId = session.Id,
                });
            }
            await db.SaveChangesAsync();
        }
        supportSessions.ClearCookie(HttpContext);
        return NoContent();
    }

    /// <summary>Entering and
    /// leaving are logged with the session, but aren't changes in the
    /// school (the log's query spells it out for SQL).</summary>
    public static bool IsEnteringOrLeaving(string path) =>
        path.StartsWith("/api/support-sessions") || path.EndsWith("/support-sessions");
}

/// <param name="Entry">The fragment's <c>entry</c>: the payload and its signature.</param>
public record EnterSupportRequest(string? Entry);

public record EndSupportSessionRequest(string? Result);
