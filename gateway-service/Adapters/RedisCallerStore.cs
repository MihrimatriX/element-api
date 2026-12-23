using Element.Gateway.Callers;
using Element.Shared.ApiKeys;
using Element.Shared.Sessions;
using StackExchange.Redis;

namespace Element.Gateway.Adapters;

/// <summary>
/// The Redis side of the caller checks: remembered API keys, ended sessions and the per-second counters. Keys
/// and values that identity-service reads or writes too are defined once, in shared-lib.
/// </summary>
public sealed class RedisCallerStore(IConnectionMultiplexer redis, ILogger<RedisCallerStore> logger)
    : IRememberedKeys, IEndedSessions, IRequestCounter
{
    private const string CounterPrefix = "ratelimit:";

    // Each counter covers one second; Redis drops it shortly after that second is over.
    private static readonly TimeSpan CounterLifetime = TimeSpan.FromSeconds(2);

    public Task<RememberedKey?> FindAsync(ApiKey key) => AskAsync("look up a remembered key", async database =>
    {
        string? entry = await database.StringGetAsync(ApiKeyCacheEntry.RedisKey(key.Hash));
        if (entry == ApiKeyCacheEntry.Revoked)
            return (RememberedKey?)new RememberedKey.Revoked();

        // Anything else that is stored here (an older format, a damaged value) proves nothing.
        return ApiKeyCacheEntry.TryReadActive(entry, out var userId, out var requestsPerSecond)
            ? new RememberedKey.Confirmed(new ApiKeyOwner(userId, requestsPerSecond))
            : null;
    });

    // NotExists: if the key was revoked while identity-service was being asked about it, the mark is already there.
    public Task RememberAsync(ApiKey key, ApiKeyOwner owner) => AskAsync("remember a key", database =>
        database.StringSetAsync(
            ApiKeyCacheEntry.RedisKey(key.Hash),
            ApiKeyCacheEntry.Active(owner.UserId, owner.RequestsPerSecond),
            ApiKeyCacheEntry.ActiveFor,
            When.NotExists));

    public Task<bool> ContainsAsync(Guid sessionId) => AskAsync("look up an ended session", async database =>
        await database.StringGetAsync(WebSession.EndedMarkRedisKey(sessionId)) == WebSession.EndedMark);

    // One transaction (MULTI/EXEC): a gateway that dies between the two commands would leave a counter that never expires.
    public Task<long> AddAsync(string callerId, long unixSecond) => AskAsync("count a request", async database =>
    {
        RedisKey counter = $"{CounterPrefix}{callerId}:{unixSecond}";
        var transaction = database.CreateTransaction();
        var count = transaction.StringIncrementAsync(counter);
        var expiry = transaction.KeyExpireAsync(counter, CounterLifetime);
        await transaction.ExecuteAsync();
        await expiry;
        return await count;
    });

    /// <summary>Runs one question and turns any failure into <see cref="UnavailableException"/>, with a warning that names no key.</summary>
    private async Task<T> AskAsync<T>(string question, Func<IDatabase, Task<T>> ask)
    {
        try
        {
            return await ask(redis.GetDatabase());
        }
        catch (Exception exception)
        {
            logger.LogWarning("Redis could not {Question}: {Failure}", question, exception.GetType().Name);
            throw new UnavailableException("Redis", exception);
        }
    }
}
