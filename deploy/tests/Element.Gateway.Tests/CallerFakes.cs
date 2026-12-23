using Element.Gateway.Callers;

namespace Element.Gateway.Tests;

/// <summary>Redis as the caller checks see it, in memory. <see cref="Down"/> makes every method fail like a Redis that is away.</summary>
internal sealed class FakeCallerStore : IRememberedKeys, IEndedSessions, IRequestCounter
{
    private readonly Dictionary<(string CallerId, long Second), long> _counts = [];

    public bool Down { get; init; }

    public bool KeysUnreadable { get; init; }

    public bool KeysUnwritable { get; init; }

    public bool SessionsUnreadable { get; init; }

    /// <summary>Requests this caller has already made in every second.</summary>
    public long AlreadyUsed { get; init; }

    public Dictionary<string, RememberedKey> Keys { get; } = [];

    public HashSet<Guid> EndedSessions { get; } = [];

    /// <summary>Everybody whose request was counted, in order.</summary>
    public List<string> Counted { get; } = [];

    public Task<RememberedKey?> FindAsync(ApiKey key) =>
        Answer(!KeysUnreadable, () => Keys.GetValueOrDefault(key.Hash));

    public Task RememberAsync(ApiKey key, ApiKeyOwner owner) =>
        Answer(!KeysUnwritable, () => Keys.TryAdd(key.Hash, new RememberedKey.Confirmed(owner)));

    public Task<bool> ContainsAsync(Guid sessionId) =>
        Answer(!SessionsUnreadable, () => EndedSessions.Contains(sessionId));

    public Task<long> AddAsync(string callerId, long unixSecond) => Answer(true, () =>
    {
        Counted.Add(callerId);
        var count = _counts.GetValueOrDefault((callerId, unixSecond), AlreadyUsed) + 1;
        _counts[(callerId, unixSecond)] = count;
        return count;
    });

    private Task<T> Answer<T>(bool works, Func<T> answer) => works && !Down
        ? Task.FromResult(answer())
        : Task.FromException<T>(new UnavailableException("Redis", new TimeoutException()));
}

/// <summary>identity-service as the caller checks see it. Knows one owner for every key, or nobody.</summary>
internal sealed class FakeKeyDirectory(ApiKeyOwner? owner = null) : IApiKeyDirectory
{
    public static readonly FakeKeyDirectory Down = new() { IsDown = true };

    public int Asked { get; private set; }

    private bool IsDown { get; init; }

    /// <summary>What happens at identity-service or in Redis while the question is on its way.</summary>
    public Action? Meanwhile { get; init; }

    public Task<ApiKeyOwner?> FindOwnerAsync(ApiKey key, CancellationToken cancellationToken)
    {
        Asked++;
        cancellationToken.ThrowIfCancellationRequested();
        Meanwhile?.Invoke();
        return IsDown
            ? Task.FromException<ApiKeyOwner?>(new UnavailableException("identity-service", new HttpRequestException()))
            : Task.FromResult(owner);
    }
}

/// <summary>A clock a test sets by hand.</summary>
internal sealed class ManualClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}
