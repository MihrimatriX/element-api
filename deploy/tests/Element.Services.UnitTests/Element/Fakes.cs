using Element.Services.Element.Core.Application.Ports;
using Element.Services.Element.Core.Domain;
using Element.Services.Element.Core.Entities;

namespace Element.Services.UnitTests.Element;

/// <summary>A clock that stands still until a test moves it. A timeout measured with it ends when it is moved past its end.</summary>
internal sealed class ManualClock : TimeProvider
{
    private readonly List<ManualTimer> _timers = [];

    public DateTimeOffset Now { get; private set; } = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public void Advance(TimeSpan by)
    {
        Now += by;
        List<ManualTimer> due;
        lock (_timers)
        {
            due = _timers.Where(timer => timer.DueAt <= Now).ToList();
            _timers.RemoveAll(due.Contains);
        }

        due.ForEach(timer => timer.Ring());
    }

    public override DateTimeOffset GetUtcNow() => Now;

    public override long GetTimestamp() => Now.UtcTicks;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, () => callback(state));
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>Rings once; nothing tested here uses a repeating timer.</summary>
    private sealed class ManualTimer(ManualClock clock, Action ring) : ITimer
    {
        public DateTimeOffset DueAt { get; private set; }

        public void Ring() => ring();

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (clock._timers)
            {
                clock._timers.Remove(this);
                if (dueTime != Timeout.InfiniteTimeSpan)
                {
                    DueAt = clock.Now + dueTime;
                    clock._timers.Add(this);
                }
            }

            return true;
        }

        public void Dispose() => Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>
/// The market's database and outbox in memory: the elements, the trades that moved a price and what was written to the
/// ledger. Like the real one it only hands out elements inside a transaction, and forgets what a failed one wrote.
/// </summary>
internal sealed class InMemoryMarket(params ChemicalElement[] elements) : IElementStore, ITradeBook, IPriceLedger
{
    private readonly List<TradeMarker> _pendingMarkers = [];
    private readonly List<IReadOnlyCollection<PriceChanged>> _pendingChanges = [];
    private bool _inTransaction;

    public List<TradeMarker> Markers { get; } = [];

    /// <summary>One entry per message: the price changes that were announced together.</summary>
    public List<IReadOnlyCollection<PriceChanged>> Announced { get; } = [];

    public async Task<T> InTransactionAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        _inTransaction = true;
        try
        {
            var result = await work(ct);
            Markers.AddRange(_pendingMarkers);
            Announced.AddRange(_pendingChanges);
            return result;
        }
        finally
        {
            _pendingMarkers.Clear();
            _pendingChanges.Clear();
            _inTransaction = false;
        }
    }

    public Task<ChemicalElement?> LockAsync(ElementSymbol symbol, CancellationToken ct) =>
        Task.FromResult(Locked().FirstOrDefault(element => element.Is(symbol)));

    public Task<IReadOnlyList<ChemicalElement>> LockAsync(IReadOnlyCollection<ElementSymbol> symbols, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ChemicalElement>>(Locked().Where(element => symbols.Any(element.Is)).ToList());

    public Task<IReadOnlyList<ChemicalElement>> LockAllAsync(CancellationToken ct) => Task.FromResult(Locked());

    public Task<TradeMarker?> FindAsync(Guid tradeId, CancellationToken ct) =>
        Task.FromResult(Markers.FirstOrDefault(marker => marker.OrderId == tradeId));

    public void Add(TradeMarker marker) => _pendingMarkers.Add(marker);

    public Task RecordAsync(IReadOnlyCollection<PriceChanged> changes, CancellationToken ct)
    {
        _pendingChanges.Add(changes);
        return Task.CompletedTask;
    }

    public Task<int> DeleteBeforeAsync(DateTime cutoff, CancellationToken ct) => Task.FromResult(0);

    private IReadOnlyList<ChemicalElement> Locked() =>
        _inTransaction ? elements : throw new InvalidOperationException("Elements can only be locked inside a transaction.");
}

/// <summary>Both read ports over fixed data. The live row and the shared copy can differ, as they do for a few seconds in real life.</summary>
internal sealed class FixedReads : ICatalogueSnapshot, ILiveElements
{
    public static readonly DateTime ReadAt = new(2026, 12, 23, 9, 59, 57, DateTimeKind.Utc);

    public IReadOnlyList<ChemicalElement> Shared { get; init; } = [];
    public IReadOnlyList<ChemicalElement>? Live { get; init; }
    public Dictionary<string, decimal> OpenPrices { get; init; } = [];
    public MarketDay Day { get; init; } = new(null, null, null, 0m, []);
    public List<ElementPriceHistory> History { get; init; } = [];
    public List<ElementCategory> Categories { get; init; } = [];

    public Task<ElementList> ElementsAsync(CancellationToken ct) => Task.FromResult(new ElementList(Shared, ReadAt));

    public Task<IReadOnlyDictionary<string, decimal>> OpenPricesAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<string, decimal>>(OpenPrices);

    public Task<MarketDay> DayOfAsync(ElementSymbol symbol, CancellationToken ct) => Task.FromResult(Day);

    public Task<IReadOnlyList<ElementCategory>> CategoriesAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ElementCategory>>(Categories);

    public Task<ChemicalElement?> FindAsync(ElementSymbol symbol, CancellationToken ct) =>
        Task.FromResult((Live ?? Shared).FirstOrDefault(element => element.Is(symbol)));

    public Task<IReadOnlyList<ElementPriceHistory>> NewestPricesAsync(ElementSymbol symbol, int limit, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ElementPriceHistory>>(History.Take(limit).ToList());
}
