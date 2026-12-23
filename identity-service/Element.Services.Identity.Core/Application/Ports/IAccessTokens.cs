namespace Element.Services.Identity.Core.Application.Ports;

/// <summary>Issues the short-lived access tokens of a web session.</summary>
public interface IAccessTokens
{
    /// <summary>How long a new token is valid.</summary>
    TimeSpan Lifetime { get; }

    /// <summary>A signed token that names the account, its security stamp and the session.</summary>
    string Issue(Account account, Guid sessionId);
}
