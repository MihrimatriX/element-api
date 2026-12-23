namespace Element.Gateway.Callers;

/// <summary>The account an active API key belongs to and the requests per second that key may make.</summary>
public sealed record ApiKeyOwner
{
    /// <summary>Refuses an owner without an account or without a quota: an answer like that names nobody.</summary>
    public ApiKeyOwner(Guid userId, int requestsPerSecond)
    {
        if (userId == Guid.Empty)
            throw new ArgumentException("An API key belongs to an account.", nameof(userId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(requestsPerSecond);

        UserId = userId;
        RequestsPerSecond = requestsPerSecond;
    }

    public Guid UserId { get; }

    public int RequestsPerSecond { get; }
}

/// <summary>What the gateway remembers about a key from an earlier request. Nothing at all is the usual third case.</summary>
public abstract record RememberedKey
{
    private RememberedKey() { }

    /// <summary>identity-service confirmed the key less than half a minute ago.</summary>
    public sealed record Confirmed(ApiKeyOwner Owner) : RememberedKey;

    /// <summary>identity-service said the key is no longer valid. It outranks a confirmation (ADR 0007).</summary>
    public sealed record Revoked : RememberedKey;
}
