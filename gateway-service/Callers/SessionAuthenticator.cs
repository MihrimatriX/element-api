namespace Element.Gateway.Callers;

/// <summary>
/// Decides whether a web session may call a protected route (ADR 0009): the token was valid, identity-service
/// has not ended the session since, and the account is within its quota. identity-service is not asked.
/// </summary>
public sealed class SessionAuthenticator(IEndedSessions endedSessions, CallerQuota quota)
{
    /// <summary>
    /// Requests per second one signed-in account may make through the web app, all its tabs and browsers
    /// together. The same number as the highest limit of an API key.
    /// </summary>
    public const int RequestsPerSecond = 10;

    private const string CallerPrefix = "user:";

    /// <summary>Checks the session its access token named, or null when the token was not a valid one.</summary>
    public async Task<CallerCheck> CheckAsync(WebSessionIdentity? presented)
    {
        if (presented is not { } session)
            return new CallerCheck.SessionEnded();

        try
        {
            if (await endedSessions.ContainsAsync(session.SessionId))
                return new CallerCheck.SessionEnded();
        }
        catch (UnavailableException)
        {
            // Nobody else is asked about a session, so not knowing is a refusal. A 401 would be wrong: it would
            // make the web app sign the user out over an outage.
            return new CallerCheck.CallerStoreUnavailable();
        }

        return await quota.SpendAsync(session.UserId, $"{CallerPrefix}{session.UserId:N}", RequestsPerSecond);
    }
}
