using Element.Services.Identity.Core.Application.Ports;

namespace Element.Services.Identity.Core.Application;

/// <summary>What a sign-up came to.</summary>
public abstract record RegistrationOutcome
{
    private RegistrationOutcome()
    {
    }

    public sealed record Registered : RegistrationOutcome;

    public sealed record CaptchaRefused : RegistrationOutcome;

    /// <summary>The address is taken or the password is too short; <paramref name="Errors"/> says which.</summary>
    public sealed record Invalid(IReadOnlyList<AccountError> Errors) : RegistrationOutcome;
}

/// <summary>Optional parts that depend on how this deployment is configured.</summary>
public sealed record AccountCapabilities(bool Mail, bool Captcha);

/// <summary>Opens an account and shows it to its owner.</summary>
public sealed class AccountService(IAccounts accounts, ICaptchaVerifier captcha, IAccountMailer mailer, TimeProvider clock)
{
    /// <summary>
    /// Creates an account after the captcha check. One address has one account; the unique index of the
    /// database decides between sign-ups that arrive at once.
    /// </summary>
    public async Task<RegistrationOutcome> RegisterAsync(
        string email, string password, string firstName, string lastName, string? captchaToken, CancellationToken ct)
    {
        if (!await captcha.VerifyAsync(captchaToken, ct))
        {
            return new RegistrationOutcome.CaptchaRefused();
        }

        var errors = await accounts.CreateAsync(new NewAccount(email, firstName, lastName, clock.GetUtcNow().UtcDateTime), password);
        return errors.Count == 0 ? new RegistrationOutcome.Registered() : new RegistrationOutcome.Invalid(errors);
    }

    /// <summary>The account, or null when it no longer exists.</summary>
    public Task<Account?> FindAsync(Guid userId) => accounts.FindAsync(userId);

    public AccountCapabilities Capabilities() => new(mailer.Enabled, captcha.Enabled);
}
