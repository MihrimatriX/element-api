using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Core.Entities;
using Element.Shared.ApiKeys;
using Element.Shared.Sessions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Element.Services.Identity.Infrastructure.Services;

/// <summary>Writes the revoked and ended marks to the Redis the gateway reads (<c>RedisConnection</c>).</summary>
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
        EndedMarkLifetime = WebSession.EndedMarkLifetime(TokenService.ReadAccessTokenLifetime(configuration));
        var options = ConfigurationOptions.Parse(configuration["RedisConnection"] ?? DefaultRedisConnection);
        // Start without Redis and keep trying in the background; a write made while it is away fails at once.
        options.AbortOnConnectFail = false;
        options.BacklogPolicy = BacklogPolicy.FailFast;
        options.ConnectTimeout = (int)RedisPatience.TotalMilliseconds;
        // The library's default is three connect rounds, and the first request would wait for all of them.
        options.ConnectRetry = 1;
        options.AsyncTimeout = (int)RedisPatience.TotalMilliseconds;
        _redis = new Lazy<Task<ConnectionMultiplexer>>(() => ConnectionMultiplexer.ConnectAsync(options));
    }

    /// <inheritdoc />
    public TimeSpan EndedMarkLifetime { get; }

    /// <inheritdoc />
    public async Task MarkRevokedAsync(IReadOnlyCollection<SecretHash> keyHashes)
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
                ApiKeyCacheEntry.RedisKey(keyHash.Value), ApiKeyCacheEntry.Revoked, ApiKeyCacheEntry.RevokedFor)));
        }
        catch (Exception error)
        {
            _logger.LogWarning(error,
                "Could not mark {KeyCount} revoked API keys in Redis; the gateway may accept them for up to {Seconds} more seconds",
                keyHashes.Count, ApiKeyCacheEntry.ActiveFor.TotalSeconds);
        }
    }

    /// <inheritdoc />
    public async Task<bool> MarkSessionsEndedAsync(IReadOnlyCollection<Guid> sessionIds)
    {
        if (sessionIds.Count == 0)
        {
            return true;
        }

        try
        {
            var redis = (await _redis.Value).GetDatabase();
            await Task.WhenAll(sessionIds.Select(sessionId => redis.StringSetAsync(
                WebSession.EndedMarkRedisKey(sessionId), WebSession.EndedMark, EndedMarkLifetime)));
            return true;
        }
        catch (Exception error)
        {
            _logger.LogWarning(error,
                "Could not mark {SessionCount} ended web sessions in Redis; the gateway may accept their access tokens until the marks are written or the tokens run out",
                sessionIds.Count);
            return false;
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
