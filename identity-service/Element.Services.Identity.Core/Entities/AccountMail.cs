namespace Element.Services.Identity.Core.Entities;

/// <summary>Why an account gets a mail; each reason has its own throttle.</summary>
public enum AccountMailPurpose
{
    PasswordReset,
    EmailVerification,
}

/// <summary>One plain-text mail to the address of an account.</summary>
public sealed record AccountMail(string To, string Subject, string Body)
{
    /// <summary>
    /// An account gets at most one mail per purpose in this time: it caps what someone who types in another
    /// person's address can do to that inbox, and to the SMTP quota.
    /// </summary>
    public static readonly TimeSpan QuietTime = TimeSpan.FromMinutes(2);

    /// <summary>The link in the body is a credential, so it stays out of anything that prints this object.</summary>
    public override string ToString() => $"AccountMail {{ Subject = {Subject} }}";
}
