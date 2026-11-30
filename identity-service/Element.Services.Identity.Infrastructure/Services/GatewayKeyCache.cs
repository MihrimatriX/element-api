using Element.Shared.ApiKeys;
using Element.Shared.Sessions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Element.Services.Identity.Infrastructure.Services;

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
    /// stops accepting them when its entry runs out.
    /// </summary>
    Task MarkRevokedAsync(IReadOnlyCollection<string> keyHashes);

    /// <summary>
    /// Marks these web sessions as ended, so the gateway refuses their access tokens from the next request on
    /// and not only when the tokens run out (ADR 0009). Call it after the sessions are deleted and committed.
    /// Never throws. When Redis cannot be reached the sessions are still gone from the database: they cannot
    /// be renewed, identity-service refuses their tokens at once, and the gateway does when they run out.
    /// </summary>
    Task MarkSessionsEndedAsync(IReadOnlyCollection<Guid> sessionIds);
}

/// <summary>Writes the revoked and ended marks to the Redis the gateway reads (<c>RedisConnection</c>).</summary>
public sealed class RedisGatewayKeyCache : IGatewayKeyCache, IAsyncDisposable
{
    private const string DefaultRedisConnection = "localhost:6379";

    /// <summary>Connecting and each write give up after this long; revoking a key must not wait for Redis.</summary>
    private static readonly TimeSpan RedisPatience = TimeSpan.FromSeconds(2);

    private readonly Lazy<Task<ConnectionMultiplexer>> _redis;
    private readonly ILogger<RedisGatewayKeyCache> _logger;
    private readonly TimeSpan _endedMarkLifetime;

    /// <summary>Reads the connection string; the connection itself is opened by the first revocation.</summary>
    public RedisGatewayKeyCache(IConfiguration configuration, ILogger<RedisGatewayKeyCache> logger)
    {
        _logger = logger;
        _endedMarkLifetime = WebSession.EndedMarkLifetime(TokenService.ReadAccessTokenLifetime(configuration));
        var options = ConfigurationOptions.Parse(configuration["RedisConnection"] ?? DefaultRedisConnection);
        // Start without Redis and keep trying in the background; a write made while it is away fails at once.
        options.AbortOnConnectFail = false;
        options.BacklogPolicy = BacklogPolicy.FailFast;
        options.ConnectTimeout = (int)RedisPatience.TotalMilliseconds;
        options.AsyncTimeout = (int)RedisPatience.TotalMilliseconds;
        _redis = new Lazy<Task<ConnectionMultiplexer>>(() => ConnectionMultiplexer.ConnectAsync(options));
    }

    /// <inheritdoc />
    public async Task MarkRevokedAsync(IReadOnlyCollection<string> keyHashes)
    {
        if (keyHashes.Count == 0)
        {
            return;
        }

        try
        {
            var redis = (await _redis.Value).GetDatabase();
            // Overwrites whatever the gateway stored; the gateway only writes where nothing is stored.
            await Task.WhenAll(keyHashes.Select(keyHash => redis.StringSetAsync(
                ApiKeyCacheEntry.RedisKey(keyHash), ApiKeyCacheEntry.Revoked, ApiKeyCacheEntry.RevokedFor)));
        }
        catch (Exception error)
        {
            _logger.LogWarning(error,
                "Could not mark {KeyCount} revoked API keys in Redis; the gateway may accept them for up to {Seconds} more seconds",
                keyHashes.Count, ApiKeyCacheEntry.ActiveFor.TotalSeconds);
        }
    }

    /// <inheritdoc />
    public async Task MarkSessionsEndedAsync(IReadOnlyCollection<Guid> sessionIds)
    {
        if (sessionIds.Count == 0)
        {
            return;
        }

        try
        {
            var redis = (await _redis.Value).GetDatabase();
            await Task.WhenAll(sessionIds.Select(sessionId => redis.StringSetAsync(
                WebSession.EndedMarkRedisKey(sessionId), WebSession.EndedMark, _endedMarkLifetime)));
        }
        catch (Exception error)
        {
            _logger.LogWarning(error,
                "Could not mark {SessionCount} ended web sessions in Redis; the gateway may accept their access tokens for up to {Minutes} more minutes",
                sessionIds.Count, Math.Ceiling(_endedMarkLifetime.TotalMinutes));
        }
    }

    /// <summary>Closes the Redis connection if one was opened.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_redis.IsValueCreated && _redis.Value.IsCompletedSuccessfully)
        {
            await _redis.Value.Result.DisposeAsync();
        }
    }
}
