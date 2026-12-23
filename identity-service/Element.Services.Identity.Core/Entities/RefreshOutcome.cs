namespace Element.Services.Identity.Core.Entities;

/// <summary>What presenting a refresh token to its session leads to (<see cref="UserSession.Refresh"/>).</summary>
public abstract record RefreshOutcome
{
    private RefreshOutcome()
    {
    }

    /// <summary>It was the session's current token. The session was extended and <paramref name="Next"/> replaces it.</summary>
    public sealed record Renewed(RefreshToken Next) : RefreshOutcome;

    /// <summary>
    /// The token this session replaced a moment ago. Two tabs asked at once, or the answer to the first request
    /// was lost. The session is left as it is, and <paramref name="Next"/> is the token that request was answered
    /// with. It is null when this server cannot make that token again: a replica from before tokens were derived,
    /// or one with another secret, replaced it.
    /// </summary>
    public sealed record JustReplaced(RefreshToken? Next) : RefreshOutcome;

    /// <summary>
    /// A token that was replaced longer ago. Whoever holds the current one and whoever sent this one are not
    /// the same browser, so the session has to end (ADR 0009).
    /// </summary>
    public sealed record Reused : RefreshOutcome;

    /// <summary>The session's time was up before the token was presented.</summary>
    public sealed record Expired : RefreshOutcome;
}
