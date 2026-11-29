using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Soovioo.Api.Data;

namespace Soovioo.Api.Backoffice;

/// <summary>The instance's secret for the backoffice after it rotated it (one row). It's
/// used while the configured secret (<see cref="BackofficeOptions.Secret"/>) is still
/// the one it was rotated from: an operator who puts a new secret in the
/// configuration overrides it.</summary>
public class BackofficeCredential
{
    public const int SingleId = 1;

    public int Id { get; set; } = SingleId;
    public required string Secret { get; set; }

    /// <summary>SHA-256 (hex) of the configured secret when this one was stored.</summary>
    public required string ConfiguredSecretHash { get; set; }

    public DateTimeOffset RotatedAt { get; set; }
}

public interface IBackofficeSecretStore
{
    Task<BackofficeCredential?> LoadAsync(CancellationToken cancellationToken);
    Task SaveAsync(string secret, string configuredSecretHash, DateTimeOffset rotatedAt, CancellationToken cancellationToken);
}

/// <summary>For the client, which lives for the app's lifetime: a database of its own per call.</summary>
public class BackofficeSecretStore(IServiceScopeFactory scopes) : IBackofficeSecretStore
{
    public static string Hash(string secret) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    public async Task<BackofficeCredential?> LoadAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.BackofficeCredentials.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == BackofficeCredential.SingleId, cancellationToken);
    }

    public async Task SaveAsync(string secret, string configuredSecretHash, DateTimeOffset rotatedAt, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var credential = await db.BackofficeCredentials.FindAsync([BackofficeCredential.SingleId], cancellationToken);
        if (credential is null)
        {
            db.BackofficeCredentials.Add(new BackofficeCredential
            {
                Secret = secret, ConfiguredSecretHash = configuredSecretHash, RotatedAt = rotatedAt,
            });
        }
        else
        {
            credential.Secret = secret;
            credential.ConfiguredSecretHash = configuredSecretHash;
            credential.RotatedAt = rotatedAt;
        }
        await db.SaveChangesAsync(cancellationToken);
    }
}
