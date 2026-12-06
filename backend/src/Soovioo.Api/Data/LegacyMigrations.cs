using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Soovioo.Api.Data;

/// <summary>The migrations up to <see cref="Last"/> were merged into
/// InitialSchema, which creates the same schema. A database migrated that
/// far keeps its data: its history is rewritten to InitialSchema alone. To
/// be removed once no such database is left (the first release with
/// InitialSchema, #344).</summary>
public static class LegacyMigrations
{
    public const string Last = "20261129164416_BackofficeCredential";

    public static void Adopt(AppDbContext db)
    {
        var applied = db.Database.GetAppliedMigrations().ToList();
        var initial = db.Database.GetMigrations().First();
        if (applied.Count == 0 || applied.Contains(initial))
        {
            return;
        }
        if (!applied.Contains(Last))
        {
            throw new InvalidOperationException(
                $"The database is migrated only to {applied.Max()}. Migrate it to {Last} with an older version first, or create it anew.");
        }

        using var transaction = db.Database.BeginTransaction();
        db.Database.ExecuteSql($"""DELETE FROM "__EFMigrationsHistory" """);
        db.Database.ExecuteSql(
            $"""INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion") VALUES ({initial}, {ProductInfo.GetVersion()})""");
        transaction.Commit();
    }
}
