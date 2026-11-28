using Microsoft.EntityFrameworkCore;
using Soovioo.Api.Auth;
using Soovioo.Api.Data;

namespace Soovioo.Api.Support;

/// <summary>The instance's technical account a support session runs on while
/// the support is in as the school's admin (the token's user, the author of
/// what it writes). No school, no role, no password: nobody logs in with it,
/// and it sees nothing by itself — the support token's school does.</summary>
public static class SupportCarrier
{
    public const string Username = "podpora";

    public static Task<User?> FindAsync(AppDbContext db) =>
        db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.SchoolId == null && u.Username == Username);

    /// <summary>At startup, so the first entry has it.</summary>
    public static async Task EnsureAsync(AppDbContext db)
    {
        if (await FindAsync(db) is null)
        {
            db.Users.Add(new User { Username = Username, PasswordHash = "", SchoolId = null });
            await db.SaveChangesAsync();
        }
    }
}
