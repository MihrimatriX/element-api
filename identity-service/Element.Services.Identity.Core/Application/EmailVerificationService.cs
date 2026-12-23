using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Core.Entities;

namespace Element.Services.Identity.Core.Application;

/// <summary>Proves that the address of an account belongs to its owner: a link by mail, and the link coming back.</summary>
public sealed class EmailVerificationService(
    IAccounts accounts,
    IEmailConfirmation confirmation,
    IAccountMailer mailer,
    IMailSlots mailSlots,
    AccountMails mails,
    ITransactions transactions,
    TimeProvider clock)
{
    /// <summary>
    /// Sends a verification link to the signed-in user and waits for the SMTP server. Nothing is sent to an
    /// address that is already verified, or when a link went out within <see cref="AccountMail.QuietTime"/>.
    /// </summary>
    public async Task<MailRequestOutcome> SendLinkAsync(Guid userId, CancellationToken ct)
    {
        if (!mailer.Enabled)
        {
            return MailRequestOutcome.MailNotConfigured;
        }

        var account = await accounts.FindAsync(userId);
        if (account is null)
        {
            return MailRequestOutcome.AccountGone;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        if (account.EmailConfirmed || !await mailSlots.TryClaimAsync(userId, AccountMailPurpose.EmailVerification, now, now - AccountMail.QuietTime))
        {
            return MailRequestOutcome.Accepted;
        }

        if (await mailer.SendAsync(mails.EmailVerification(account.Email, await confirmation.NewTokenAsync(userId)), ct))
        {
            return MailRequestOutcome.Accepted;
        }

        // Kept, the claim would answer the next two minutes with "sent" although nothing was.
        await mailSlots.GiveBackAsync(userId, AccountMailPurpose.EmailVerification, now);
        return MailRequestOutcome.MailNotTaken;
    }

    /// <summary>Marks the address as verified; false for an unknown address as well as for a bad link.</summary>
    public async Task<bool> VerifyAsync(string email, string token)
    {
        var known = await accounts.FindByEmailAsync(email);
        if (known is null)
        {
            return false;
        }

        await using var transaction = await transactions.BeginAsync();
        if (await accounts.LockAsync(known.Id) is null || !await confirmation.ConfirmAsync(known.Id, token))
        {
            return false;
        }

        await transaction.CommitAsync();
        return true;
    }
}
