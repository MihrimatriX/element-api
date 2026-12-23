using Element.Services.Identity.Core.Entities;

namespace Element.Services.Identity.Core.Application.Ports;

/// <summary>
/// The gateway remembers a confirmed API key in Redis for 30 seconds instead of asking on every request
/// (ADR 0007), and trusts the access token of a web session until it runs out (ADR 0009). This is how
/// identity-service tells it that a key or a session stopped being valid before that time is up.
/// </summary>
public interface IGatewayKeyCache
{
    /// <summary>
    /// Marks the keys with these hashes as revoked, so the gateway refuses them from the next request on.
    /// Call it after the change is committed: a mark for a key that is still valid would lock its owner out.
    /// Never throws. When Redis cannot be reached the keys stay revoked in the database, and the gateway
    /// stops accepting them when its entry runs out, within 30 seconds.
    /// </summary>
    Task MarkRevokedAsync(IReadOnlyCollection<SecretHash> keyHashes);

    /// <summary>
    /// Marks these web sessions as ended, so the gateway refuses their access tokens from the next request on
    /// and not only when the tokens run out. Call it after the sessions are deleted and committed. Never throws;
    /// false when Redis could not be reached, and then the mark is still owed (<see cref="EndedSession"/>).
    /// </summary>
    Task<bool> MarkSessionsEndedAsync(IReadOnlyCollection<Guid> sessionIds);

    /// <summary>How long after its end a session's access tokens could still pass the gateway without a mark.</summary>
    TimeSpan EndedMarkLifetime { get; }
}
