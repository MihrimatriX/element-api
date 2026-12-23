using Element.Services.Identity.Core.Entities;

namespace Element.Services.Identity.Core.Application.Ports;

/// <summary>Sends account e-mails and says whether this deployment can send any.</summary>
public interface IAccountMailer
{
    /// <summary>True when an SMTP host and a sender address are configured.</summary>
    bool Enabled { get; }

    /// <summary>Sends one mail and waits; false when the server is away or refuses, which is logged without the address.</summary>
    Task<bool> SendAsync(AccountMail mail, CancellationToken ct);

    /// <summary>Starts sending and returns at once; a mail that fails is only logged.</summary>
    void SendInBackground(AccountMail mail);
}

/// <summary>Remembers when the last mail of each purpose went to an account.</summary>
public interface IMailSlots
{
    /// <summary>
    /// Takes the right to send one mail now. False when one went out after <paramref name="unlessSentAfter"/>.
    /// One atomic write: of two requests at once, one gets it.
    /// </summary>
    Task<bool> TryClaimAsync(Guid userId, AccountMailPurpose purpose, DateTime now, DateTime unlessSentAfter);

    /// <summary>Gives the right taken at <paramref name="claimedAt"/> back, because its mail never went out.</summary>
    Task GiveBackAsync(Guid userId, AccountMailPurpose purpose, DateTime claimedAt);
}
