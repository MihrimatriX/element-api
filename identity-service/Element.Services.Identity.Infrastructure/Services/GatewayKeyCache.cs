using Element.Shared.ApiKeys;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Element.Services.Identity.Infrastructure.Services;

/// <summary>
/// The gateway remembers a confirmed API key in Redis for 30 seconds instead of asking on every request
/// (ADR 0007). This is how identity-service tells it that a key stopped being valid before that time is up.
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
}

/// <summary>Writes the revoked mark to the Redis the gateway reads (<c>RedisConnection</c>).</summary>
public sealed class RedisGatewayKeyCache : IGatewayKeyCache, IAsyncDisposable
{
    private const string DefaultRedisConnection = "localhost:6379";

    /// <summary>Connecting and each write give up after this long; revoking a key must not wait for Redis.</summary>
    private static readonly TimeSpan RedisPatience = TimeSpan.FromSeconds(2);

    private readonly Lazy<Task<ConnectionMultiplexer>> _redis;
    private readonly ILogger<RedisGatewayKeyCache> _logger;

    /// <summary>Reads the connection string; the connection itself is opened by the first revocation.</summary>
    public RedisGatewayKeyCache(IConfiguration configuration, ILogger<RedisGatewayKeyCache> logger)
    {
        _logger = logger;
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

    /// <summary>Closes the Redis connection if one was opened.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_redis.IsValueCreated && _redis.Value.IsCompletedSuccessfully)
        {
            await _redis.Value.Result.DisposeAsync();
        }
    }
}
