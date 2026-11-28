using Microsoft.EntityFrameworkCore;
using Soovioo.Api.Data;

namespace Soovioo.Api.Evidence;

public static class SchoolDtos
{
    public static async Task<SchoolDto> ToDtoAsync(AppDbContext db, School school) => new(
        school.Id, school.Name, school.Slug, school.CreatedAt, school.Izo, school.RedIzo,
        school.Street, school.City, school.PostalCode, school.District, school.DirectorName, school.Email, school.Phone,
        school.BankAccountNumber,
        school.Type,
        await db.Students.CountAsync(s => s.SchoolId == school.Id),
        await db.Users.CountAsync(u => u.SchoolId == school.Id),
        school.IsDemo,
        school.ExpiresAt,
        school.SetupCompletedAt);
}

public record SetSchoolMatrikaIdsRequest(string? Izo, string? RedIzo);

public record SetSchoolTypeRequest(SchoolType Type);

/// <param name="District">One of <see cref="SchoolYears.Districts.All"/>.</param>
public record SetSchoolDetailsRequest(
    string Name, string? Street, string? City, string? PostalCode, string? DirectorName, string? Email, string? Phone, string? District = null);

public record SchoolDto(
    int Id,
    string Name,
    string Slug,
    DateTimeOffset CreatedAt,
    string? Izo,
    string? RedIzo,
    string? Street,
    string? City,
    string? PostalCode,
    string? District,
    string? DirectorName,
    string? Email,
    string? Phone,
    string? BankAccountNumber,
    SchoolType Type,
    int StudentCount,
    int UserCount,
    bool IsDemo = false,
    DateTimeOffset? ExpiresAt = null,
    DateTimeOffset? SetupCompletedAt = null);
