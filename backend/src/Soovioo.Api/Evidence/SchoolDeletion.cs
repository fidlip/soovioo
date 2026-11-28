using Microsoft.EntityFrameworkCore;
using Soovioo.Api.Data;

namespace Soovioo.Api.Evidence;

/// <summary>Deleting a school: the backoffice's <c>DeleteSchool</c> command.</summary>
public static class SchoolDeletion
{
    public const string HasUsersMessage = "Škola má uživatele — nelze smazat.";

    public enum Result
    {
        Deleted,
        NotFound,
        HasUsers,
    }

    /// <summary>A demo goes with everything in it; any other school only while
    /// it has no users.</summary>
    public static async Task<Result> DeleteAsync(AppDbContext db, int id, Demo.DemoSchoolPurger? demoPurger)
    {
        var school = await db.Schools.FindAsync(id);
        if (school is null)
        {
            return Result.NotFound;
        }

        // A demo goes with everything in it — that's what demos are for.
        if (school.IsDemo && demoPurger is not null)
        {
            await demoPurger.PurgeAsync(id, deleteSchool: true);
            return Result.Deleted;
        }

        if (await db.Users.IgnoreQueryFilters().AnyAsync(u => u.SchoolId == id))
        {
            return Result.HasUsers;
        }

        db.Schools.Remove(school);
        await db.SaveChangesAsync();
        return Result.Deleted;
    }
}
