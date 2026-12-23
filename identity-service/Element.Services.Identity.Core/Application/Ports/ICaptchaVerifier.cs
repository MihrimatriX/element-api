namespace Element.Services.Identity.Core.Application.Ports;

/// <summary>Checks the human-verification (captcha) token sent with sign-up and sign-in.</summary>
public interface ICaptchaVerifier
{
    /// <summary>True when a captcha secret is configured, i.e. tokens are really checked.</summary>
    bool Enabled { get; }

    /// <summary>Returns true when the token is accepted, and always true while the check is disabled.</summary>
    Task<bool> VerifyAsync(string? token, CancellationToken ct = default);
}
