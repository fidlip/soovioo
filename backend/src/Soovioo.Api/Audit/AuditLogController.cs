using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Soovioo.Api.Auth;
using Soovioo.Api.Common;
using Soovioo.Api.Data;

namespace Soovioo.Api.Audit;

/// <summary>Agenda "Logy": the school's own log — support mode included,
/// flagged.</summary>
[ApiController]
[Route("api/audit-logs")]
[Authorize]
[RequirePermission(Permission.AuditLog)]
public class AuditLogController(AppDbContext db) : ControllerBase
{
    private const int MaxPageSize = 100;
    private const int MaxActionOptions = 50;

    [HttpGet]
    public async Task<ActionResult<PagedResult<AuditLogEntryDto>>> GetEntries(
        [FromQuery] AuditLogFilter filter, int page = 1, int pageSize = 50)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);

        var query = Filtered(filter);
        if (!string.IsNullOrEmpty(filter.Action))
        {
            query = query.Where(e => e.Action == filter.Action);
        }
        else if (!string.IsNullOrWhiteSpace(filter.ActionSearch))
        {
            var search = filter.ActionSearch.Trim();
            query = query.Where(e =>
                (e.Description != null && TextSearch.Fold(e.Description).Contains(TextSearch.Fold(search)))
                || (e.Action != null && TextSearch.Fold(e.Action).Contains(TextSearch.Fold(search))));
        }

        var total = await query.CountAsync();
        var items = await query
            .OrderByDescending(e => e.At).ThenByDescending(e => e.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(e => new AuditLogEntryDto(
                e.Id, e.At, e.UserId, e.Username, e.UserDisplayName, e.Role, e.SupportBy, e.Method, e.Path, e.Area,
                e.Description, e.StatusCode, e.RequestBody, e.Result, e.IpAddress, e.AsUserName))
            .ToListAsync();
        return Ok(new PagedResult<AuditLogEntryDto>(items, total, page, pageSize));
    }

    /// <summary>The actions (without their subject — "Vytvořen uživatel")
    /// that occur under the other active filters, optionally only those
    /// containing <paramref name="search"/>; for the "Akce" picker.</summary>
    [HttpGet("actions")]
    public async Task<ActionResult<IReadOnlyList<string>>> GetActions([FromQuery] AuditLogFilter filter, string? search = null)
    {
        var query = Filtered(filter).Where(e => e.Action != null).Select(e => e.Action!);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(a => TextSearch.Fold(a).Contains(TextSearch.Fold(term)));
        }
        return Ok(await query.Distinct().OrderBy(a => a).Take(MaxActionOptions).ToListAsync());
    }

    /// <summary>Choices for the filters — agendas, people that appear in the
    /// log, and (with a school) its classes.</summary>
    [HttpGet("filter-options")]
    public async Task<ActionResult<AuditLogFilterOptionsDto>> GetFilterOptions()
    {
        var scope = Scope();
        var users = (await scope
                .Where(e => e.UserId != null)
                .Select(e => new { Id = e.UserId!.Value, e.Username, e.UserDisplayName })
                .Distinct()
                .ToListAsync())
            .GroupBy(u => u.Id)
            .Select(g => g.First())
            .Select(u => new AuditLogOptionDto(u.Id,
                u.UserDisplayName is null || u.UserDisplayName == u.Username
                    ? u.Username ?? $"#{u.Id}"
                    : $"{u.UserDisplayName} ({u.Username})"))
            .OrderBy(u => u.Name)
            .ToList();

        var effectiveSchool = CurrentSchoolId;
        var classes = effectiveSchool is null
            ? []
            : await db.SchoolClasses.IgnoreQueryFilters()
                .Where(c => c.SchoolId == effectiveSchool)
                .OrderBy(c => c.Name)
                .Select(c => new AuditLogOptionDto(c.Id, c.Name))
                .ToListAsync();

        return Ok(new AuditLogFilterOptionsDto(
            AuditCatalog.AllAreas,
            users,
            classes));
    }

    /// <summary>Everything but the action filter, which the entries and the
    /// action picker each apply their own way.</summary>
    private IQueryable<AuditLogEntry> Filtered(AuditLogFilter filter)
    {
        var query = Scope();
        if (filter.SchoolClassId is not null)
        {
            query = query.Where(e => e.SchoolClassId == filter.SchoolClassId);
        }
        if (filter.UserId is not null)
        {
            // Also what the support did as them.
            query = query.Where(e => e.UserId == filter.UserId || e.AsUserId == filter.UserId);
        }
        if (!string.IsNullOrEmpty(filter.Area))
        {
            query = query.Where(e => e.Area == filter.Area);
        }
        // Instants, not dates: the client knows where the viewer's day starts.
        if (filter.From is not null)
        {
            var start = filter.From.Value.ToUniversalTime();
            query = query.Where(e => e.At >= start);
        }
        if (filter.To is not null)
        {
            var end = filter.To.Value.ToUniversalTime();
            query = query.Where(e => e.At < end);
        }
        return query;
    }

    private IQueryable<AuditLogEntry> Scope()
    {
        var own = CurrentSchoolId;
        return db.AuditLogEntries.Where(e => own != null && e.SchoolId == own);
    }

    private int? CurrentSchoolId => int.TryParse(User.FindFirstValue("schoolId"), out var id) ? id : null;
}

/// <param name="SupportBy">Made in support mode by this operator.</param>
/// <param name="Result">Error message, or the new record's id.</param>
/// <param name="AsUserName">In support mode as one of the school's users:
/// who ("učitel Jan Novák"); <paramref name="Role"/> is their role then.</param>
public record AuditLogEntryDto(
    long Id, DateTimeOffset At, int? UserId, string? Username,
    string? UserDisplayName, string? Role, string? SupportBy, string Method, string Path, string Area,
    string? Description, int StatusCode, string? RequestBody, string? Result, string? IpAddress,
    string? AsUserName = null);

/// <param name="To">Exclusive.</param>
/// <param name="Action">Exact action, as picked from <c>GET actions</c>.</param>
/// <param name="ActionSearch">Typed text: description or action contains it
/// (case-insensitive). Ignored when <paramref name="Action"/> is set.</param>
public record AuditLogFilter(
    int? SchoolClassId = null, int? UserId = null, string? Area = null,
    DateTimeOffset? From = null, DateTimeOffset? To = null, string? Action = null, string? ActionSearch = null);

public record AuditLogOptionDto(int Id, string Name);

public record AuditLogFilterOptionsDto(
    IReadOnlyList<string> Areas, IReadOnlyList<AuditLogOptionDto> Users, IReadOnlyList<AuditLogOptionDto> Classes);
