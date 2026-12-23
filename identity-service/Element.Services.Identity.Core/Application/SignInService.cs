using Element.Services.Identity.Core.Application.Ports;

namespace Element.Services.Identity.Core.Application;

/// <summary>What a sign-in came to.</summary>
public abstract record SignInOutcome
{
    private SignInOutcome()
    {
    }

    public sealed record SignedIn(Account Account, SessionTokens Tokens) : SignInOutcome;

    public sealed record CaptchaRefused : SignInOutcome;

    /// <summary>Unknown address or wrong password; the caller is never told which.</summary>
    public sealed record InvalidCredentials : SignInOutcome;

    /// <summary>Too many wrong passwords in a row.</summary>
    public sealed record LockedOut : SignInOutcome;
}

/// <summary>Trades an e-mail address and a password for an open web session.</summary>
public sealed class SignInService(
    ICaptchaVerifier captcha,
    IAccounts accounts,
    IAccountPasswords passwords,
    SessionService sessions,
    ITransactions transactions)
{
    /// <summary>
    /// The attempt is decided and the session opened under the account lock. Attempts for one account take turns,
    /// so no two of them can use the same remaining attempt, and a sign-in that waited for a password change is
    /// checked against the new password. Only the hashing happens before it.
    /// </summary>
    public async Task<SignInOutcome> SignInAsync(string email, string password, string? captchaToken, CancellationToken ct)
    {
        if (!await captcha.VerifyAsync(captchaToken, ct))
        {
            return new SignInOutcome.CaptchaRefused();
        }

        var known = await accounts.FindByEmailAsync(email);
        if (known is null)
        {
            passwords.CompareWithNothing(password);
            return new SignInOutcome.InvalidCredentials();
        }

        // No cancellation from here on: an attempt counts even when the caller hangs up before the answer.
        await passwords.CompareAheadAsync(known.Id, password);
        await using var transaction = await transactions.BeginAsync();
        var account = await accounts.LockAsync(known.Id);
        if (account is null)
        {
            return new SignInOutcome.InvalidCredentials();
        }

        var check = await passwords.CheckAsync(account.Id, password);
        if (check is not PasswordCheck.Correct)
        {
            await transaction.CommitAsync();
            return check is PasswordCheck.LockedOut ? new SignInOutcome.LockedOut() : new SignInOutcome.InvalidCredentials();
        }

        var (tokens, crowdedOut) = await sessions.OpenAsync(account);
        await transaction.CommitAsync();
        await sessions.TellGatewayAsync(crowdedOut);
        return new SignInOutcome.SignedIn(account, tokens);
    }
}
