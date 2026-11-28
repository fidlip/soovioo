using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Soovioo.Api.Data;
using Soovioo.Api.Email;
using Soovioo.Api.Evidence;

namespace Soovioo.Api.Auth;

public enum InvitationKind
{
    /// <summary>A new account: set your password and log in.</summary>
    Invite,

    /// <summary>An existing account: set a new password (the old one works until then).</summary>
    PasswordReset,
}

public enum InviteOutcome
{
    Sent,
    /// <summary>No App link configuration (the 503 of SendInvite).</summary>
    NotConfigured,
    /// <summary>The e-mail couldn't be sent (SMTP missing or down).</summary>
    Failed,
}

/// <summary>The e-mailed one-time link to set one's own password
/// (<see cref="User.InvitationToken"/>, 7 days), consumed by
/// <see cref="AuthController.AcceptInvite"/>.</summary>
public class UserInvitations(
    AppDbContext db, IEmailSender emailSender, IOptions<AppLinkOptions> appLinkOptions, TimeProvider clock,
    ILogger<UserInvitations> logger)
{
    public static readonly TimeSpan Validity = TimeSpan.FromDays(7);

    public bool Configured =>
        appLinkOptions.Value.PathBasedTenant
            ? !string.IsNullOrWhiteSpace(appLinkOptions.Value.FrontendBaseUrl)
            : !string.IsNullOrWhiteSpace(appLinkOptions.Value.MainDomain);

    /// <summary>New token + the e-mail with its link; the user's person has an
    /// e-mail. The caller checks <see cref="Configured"/> first.</summary>
    public async Task SendAsync(User user, School? school = null, InvitationKind kind = InvitationKind.Invite)
    {
        school ??= await db.Schools.FirstAsync(s => s.Id == user.SchoolId);
        user.InvitationToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        user.InvitationTokenExpiresAt = clock.GetUtcNow() + Validity;
        await db.SaveChangesAsync();

        var link = $"{appLinkOptions.Value.SchoolOrigin(school.Slug)}/accept-invite?token={Uri.EscapeDataString(user.InvitationToken)}";
        var (subject, body) = kind switch
        {
            InvitationKind.PasswordReset => ($"Nové heslo do Soovioo — {school.Name}", $"""
                <p>Dobrý den,</p>
                <p>na žádost školy <strong>{school.Name}</strong> vám posíláme odkaz k nastavení nového hesla do školního systému Soovioo
                (přihlašovací jméno <strong>{user.Username}</strong>):</p>
                <p><a href="{link}">{link}</a></p>
                <p>Odkaz je platný 7 dní. Dokud ho nepoužijete, platí dosavadní heslo.</p>
                """),
            _ => ($"Pozvánka do Soovioo — {school.Name}", $"""
                <p>Dobrý den,</p>
                <p>byl(a) jste přihlášen(a) do školního systému Soovioo pro školu <strong>{school.Name}</strong>.
                Pro nastavení vlastního hesla a přihlášení klikněte na odkaz níže:</p>
                <p><a href="{link}">{link}</a></p>
                <p>Odkaz je platný 7 dní.</p>
                """),
        };
        await emailSender.SendAsync(user.Person!.Email!, subject, body);
    }

    /// <summary>Like <see cref="SendAsync"/>, but reports a missing
    /// configuration or a failed send instead of failing.</summary>
    public async Task<InviteOutcome> TrySendAsync(User user, School? school = null, InvitationKind kind = InvitationKind.Invite)
    {
        if (!Configured)
        {
            return InviteOutcome.NotConfigured;
        }
        try
        {
            await SendAsync(user, school, kind);
            return InviteOutcome.Sent;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The {Kind} for user {UserId} wasn't sent.", kind, user.Id);
            return InviteOutcome.Failed;
        }
    }
}
