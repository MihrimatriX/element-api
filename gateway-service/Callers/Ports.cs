namespace Element.Gateway.Callers;

// What the caller checks need from outside. Every method throws UnavailableException when the other side gives
// no usable answer; what that means for the caller is decided in this folder, never in an adapter.

/// <summary>identity-service, the only one who knows whose key is whose.</summary>
public interface IApiKeyDirectory
{
    /// <summary>The owner of an active key, or null for a key that is unknown or inactive.</summary>
    Task<ApiKeyOwner?> FindOwnerAsync(ApiKey key, CancellationToken cancellationToken);
}

/// <summary>The short memory of keys, shared by every gateway instance and by identity-service's revocations.</summary>
public interface IRememberedKeys
{
    Task<RememberedKey?> FindAsync(ApiKey key);

    /// <summary>Remembers a confirmed owner for a short while, unless something is stored: a revocation must stay.</summary>
    Task RememberAsync(ApiKey key, ApiKeyOwner owner);
}

/// <summary>The sessions identity-service ended before their access token ran out.</summary>
public interface IEndedSessions
{
    Task<bool> ContainsAsync(Guid sessionId);
}

/// <summary>Counts requests per caller and second, across every gateway instance.</summary>
public interface IRequestCounter
{
    /// <summary>Adds one request and returns how many this caller has made in that second, this one included.</summary>
    Task<long> AddAsync(string callerId, long unixSecond);
}

/// <summary>The service behind a port gave no usable answer.</summary>
public sealed class UnavailableException(string service, Exception cause) : Exception($"{service} is unavailable.", cause);
