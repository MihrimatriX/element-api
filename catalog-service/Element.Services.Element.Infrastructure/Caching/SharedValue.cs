using Microsoft.Extensions.Logging;

namespace Element.Services.Element.Infrastructure.Caching;

/// <summary>
/// One value that every reader shares until it is too old. When it is, the first reader starts one load and all the
/// others wait for that same load, however many arrive at once. IMemoryCache.GetOrCreateAsync lets each of them run its own
/// load: 200 callers at the moment of expiry were 30 to 90 queries for the same rows.
/// </summary>
/// <remarks>
/// One load for everybody also means that one load which never ends would stop everybody. So a load has a limit, and a
/// value that was read before is served in its place: after a second of waiting while a load is slow, and at once while
/// loads fail. Only when that value is older than <c>oldestServed</c>, or there is none, do the readers wait for the
/// load and see it fail. The load belongs to nobody: a reader that gives up stops waiting, and the load goes on.
/// </remarks>
/// <param name="name">What the value is, for the log.</param>
/// <param name="load">Reads the value; the token is cancelled when the load has taken too long.</param>
/// <param name="timeToLive">Age at which the value is read again.</param>
/// <param name="oldestServed">Age up to which the value is served when it cannot be read again.</param>
public sealed class SharedValue<T>(
    string name, Func<CancellationToken, Task<T>> load, TimeSpan timeToLive, TimeSpan oldestServed, TimeProvider clock, ILogger logger)
{
    // The loads take milliseconds. One that takes five seconds waits for something that will not come.
    private static readonly TimeSpan LoadLimit = TimeSpan.FromSeconds(5);

    // How long a reader waits for a new value when it could have the one from before.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1);

    // While loads fail, one is tried this often: soon enough to notice that the database is back.
    private static readonly TimeSpan PauseAfterFailure = TimeSpan.FromSeconds(1);

    private readonly Lock _gate = new();
    private Loaded? _last;
    private Task<T>? _running;
    private long _startedAt;
    private bool _failing;

    /// <summary>The shared value: normally at most the time to live old, and never older than the oldest that is served.</summary>
    public Task<T> GetAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_last is not { } last || AgeOf(last) >= oldestServed)
            {
                return (_running ?? Start()).WaitAsync(ct);
            }

            if (AgeOf(last) < timeToLive)
            {
                return Task.FromResult(last.Value);
            }

            if (_running is null && (!_failing || clock.GetElapsedTime(_startedAt) >= PauseAfterFailure))
            {
                Start();
            }

            var patience = _failing ? TimeSpan.Zero : Patience - clock.GetElapsedTime(_startedAt);
            return _running is null || patience <= TimeSpan.Zero
                ? Task.FromResult(last.Value)
                : NewOrLastAsync(_running, last.Value, patience, ct);
        }
    }

    private async Task<T> NewOrLastAsync(Task<T> running, T last, TimeSpan patience, CancellationToken ct)
    {
        try
        {
            return await running.WaitAsync(patience, clock, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Too slow or failed; the load itself writes the log.
            return last;
        }
    }

    private Task<T> Start()
    {
        // The age counts from the start of the load: the rows may have changed since then.
        var startedAt = _startedAt = clock.GetTimestamp();
        // On another thread, so the gate is not held while the load starts.
        return _running = Task.Run(() => LoadAsync(startedAt));
    }

    private async Task<T> LoadAsync(long startedAt)
    {
        using var limit = new CancellationTokenSource(LoadLimit, clock);
        try
        {
            // Not only the token: a driver that waits for a server gone silent may take long to notice a cancellation.
            var value = await load(limit.Token).WaitAsync(limit.Token);
            End(new Loaded(value, startedAt));
            return value;
        }
        catch (Exception ex)
        {
            End(null);
            logger.LogWarning(ex, "The {Name} could not be read; the last one is served while it is younger than {OldestServed}.", name, oldestServed);
            if (limit.IsCancellationRequested)
            {
                throw new TimeoutException($"The {name} could not be read within {LoadLimit.TotalSeconds:0} seconds.", ex);
            }

            throw;
        }
    }

    private void End(Loaded? loaded)
    {
        lock (_gate)
        {
            _last = loaded ?? _last;
            _failing = loaded is null;
            _running = null;
        }
    }

    private TimeSpan AgeOf(Loaded loaded) => clock.GetElapsedTime(loaded.At);

    private sealed record Loaded(T Value, long At);
}
