using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Core.Entities;

namespace Element.Services.Identity.Core.Application;

/// <summary>What asking for a new password came to.</summary>
public enum NewPasswordOutcome
{
    Changed,

    /// <summary>The account was deleted while the request was on its way.</summary>
    AccountGone,

    /// <summary>The proof (current password or reset link) is wrong, or the new password is not acceptable.</summary>
    Refused,

    /// <summary>Too many wrong passwords in a row.</summary>
    LockedOut,
}

/// <summary>What asking for an account mail came to.</summary>
public enum MailRequestOutcome
{
    /// <summary>Done; also when nothing was sent, which the caller is not told.</summary>
    Accepted,

    /// <summary>This deployment has no SMTP server.</summary>
    MailNotConfigured,

    /// <summary>The SMTP server is away or refused the mail; the next request may try again at once.</summary>
    MailNotTaken,

    /// <summary>The account was deleted while the request was on its way.</summary>
    AccountGone,
}

/// <summary>
/// A new password: with the current one, or with the link of a reset mail. Either way every session, API key and
/// webhook of the account ends in the same transaction (<see cref="AccountAccess"/>).
/// </summary>
public sealed class PasswordService(
    IAccounts accounts,
    IAccountPasswords passwords,
    AccountAccess access,
    IAccountMailer mailer,
    IMailSlots mailSlots,
    AccountMails mails,
    ITransactions transactions,
    TimeProvider clock)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Changes the password of a signed-in user. A wrong current password counts toward the lockout like a
    /// failed sign-in, so a stolen access token is no way to guess the password.
    /// </summary>
    public async Task<NewPasswordOutcome> ChangeAsync(Guid userId, string currentPassword, string newPassword)
    {
        await passwords.CompareAheadAsync(userId, currentPassword);
        await using var transaction = await transactions.BeginAsync();
        if (await accounts.LockAsync(userId) is null)
        {
            return NewPasswordOutcome.AccountGone;
        }

        var check = await passwords.CheckAsync(userId, currentPassword);
        if (check is not PasswordCheck.Correct || !await passwords.ChangeAsync(userId, currentPassword, newPassword))
        {
            await transaction.CommitAsync();
            return check is PasswordCheck.LockedOut ? NewPasswordOutcome.LockedOut : NewPasswordOutcome.Refused;
        }

        return await CutOffAndCommitAsync(userId, transaction);
    }

    /// <summary>
    /// Sends a reset link, at most one per account in <see cref="AccountMail.QuietTime"/>. The outcome is the
    /// same whether or not the address has an account, and the mail is not waited for: how long the SMTP
    /// server takes would tell the difference.
    /// </summary>
    public async Task<MailRequestOutcome> SendResetLinkAsync(string email)
    {
        if (!mailer.Enabled)
        {
            return MailRequestOutcome.MailNotConfigured;
        }

        var now = Now;
        var account = await accounts.FindByEmailAsync(email);
        if (account is not null && await mailSlots.TryClaimAsync(account.Id, AccountMailPurpose.PasswordReset, now, now - AccountMail.QuietTime))
        {
            mailer.SendInBackground(mails.PasswordReset(account.Email, await passwords.NewResetTokenAsync(account.Id)));
        }

        return MailRequestOutcome.Accepted;
    }

    /// <summary>
    /// Sets a new password with the token of a reset link and lifts a lockout. An unknown address and a bad
    /// link are the same <see cref="NewPasswordOutcome.Refused"/>.
    /// </summary>
    public async Task<NewPasswordOutcome> ResetAsync(string email, string resetToken, string newPassword)
    {
        var known = await accounts.FindByEmailAsync(email);
        if (known is null)
        {
            return NewPasswordOutcome.Refused;
        }

        await using var transaction = await transactions.BeginAsync();
        if (await accounts.LockAsync(known.Id) is null || !await passwords.ResetAsync(known.Id, resetToken, newPassword))
        {
            return NewPasswordOutcome.Refused;
        }

        return await CutOffAndCommitAsync(known.Id, transaction);
    }

    private async Task<NewPasswordOutcome> CutOffAndCommitAsync(Guid userId, ITransaction transaction)
    {
        var closed = await access.CutOffAsync(userId, Now);
        await transaction.CommitAsync();
        await access.TellGatewayAsync(closed);
        return NewPasswordOutcome.Changed;
    }
}
