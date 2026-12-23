namespace Element.Gateway.Callers;

/// <summary>How much of the current second's quota a caller has used, this request included.</summary>
public readonly record struct QuotaUsage(int Limit, long Used)
{
    public long Remaining => Math.Max(0, Limit - Used);

    public bool IsExceeded => Used > Limit;
}

/// <summary>
/// The answer to "who is calling a protected route?". The set is closed: a caller is accepted, or refused for
/// one of the reasons below, and <c>ApiKeyValidationMiddleware</c> has an HTTP answer for each of them.
/// </summary>
public abstract record CallerCheck
{
    private CallerCheck() { }

    /// <summary>The caller is this account and is within its quota.</summary>
    public sealed record Accepted(Guid UserId, QuotaUsage Usage) : CallerCheck;

    /// <summary>Neither an API key nor a session was sent.</summary>
    public sealed record KeyMissing : CallerCheck;

    /// <summary>What was sent as an API key does not look like one.</summary>
    public sealed record KeyMalformed : CallerCheck;

    /// <summary>The key is unknown, inactive or revoked. Which of them is not the caller's business.</summary>
    public sealed record KeyInvalid : CallerCheck;

    /// <summary>The session ran out, was ended, or never was one.</summary>
    public sealed record SessionEnded : CallerCheck;

    /// <summary>The caller is known and has used up this second.</summary>
    public sealed record QuotaExceeded(QuotaUsage Usage) : CallerCheck;

    /// <summary>identity-service could not say whose key it is.</summary>
    public sealed record IdentityUnavailable : CallerCheck;

    /// <summary>Redis could not say whether the session was ended, or how much of the quota is left.</summary>
    public sealed record CallerStoreUnavailable : CallerCheck;
}
