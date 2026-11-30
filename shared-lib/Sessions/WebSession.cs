namespace Element.Shared.Sessions;

/// <summary>
/// The web session as identity-service issues it and the gateway reads it (ADR 0009): its two cookies, the
/// token settings both sides must agree on, and the Redis mark of a session that ended before its access
/// token ran out. Both services read this one definition; a second copy that drifted would either lock the
/// web app out or leave ended sessions working.
/// </summary>
public static class WebSession
{
    /// <summary>Cookie that carries the short-lived access token (a JWT). Sent with every <c>/api/v1</c> request.</summary>
    public const string AccessCookieName = "element_session";

    /// <summary>Cookie that carries the refresh token. Sent to the session endpoints only.</summary>
    public const string RefreshCookieName = "element_refresh";

    /// <summary>Path of the access cookie: the account and commerce API, not the public science API.</summary>
    public const string AccessCookiePath = "/api/v1";

    /// <summary>Path of the refresh cookie: the endpoints that renew or end the session.</summary>
    public const string RefreshCookiePath = "/api/v1/auth/session";

    /// <summary>JWT claim that names the session an access token belongs to.</summary>
    public const string SessionIdClaim = "session_id";

    /// <summary>Issuer of the access token when <c>JwtSettings:Issuer</c> is not configured.</summary>
    public const string DefaultIssuer = "ElementGateway";

    /// <summary>Audience of the access token when <c>JwtSettings:Audience</c> is not configured.</summary>
    public const string DefaultAudience = "ElementMicroservices";

    /// <summary>
    /// How far the clocks of the service that signs a token and the one that checks it may differ. Both run
    /// in one deployment, so this is small: a 15 minute token is not quietly a 20 minute one.
    /// </summary>
    public static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);

    /// <summary>The value identity-service writes for a session that was signed out, replaced by a new password or deleted.</summary>
    public const string EndedMark = "ended";

    /// <summary>The Redis key of the mark for this session.</summary>
    public static string EndedMarkRedisKey(Guid sessionId) => $"session:{sessionId:D}";

    /// <summary>
    /// How long an ended mark stays: as long as an access token of that session can still pass the signature
    /// and lifetime check, plus a minute. After that the token is refused for its age and the mark is not needed.
    /// </summary>
    public static TimeSpan EndedMarkLifetime(TimeSpan accessTokenLifetime) =>
        accessTokenLifetime + ClockSkew + TimeSpan.FromMinutes(1);
}
