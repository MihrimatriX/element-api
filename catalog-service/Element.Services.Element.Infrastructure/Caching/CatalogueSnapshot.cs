using System.Collections.Concurrent;
using Element.Services.Element.Core.Application.Ports;
using Element.Services.Element.Core.Domain;
using Element.Services.Element.Core.Entities;
using Element.Services.Element.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Element.Services.Element.Infrastructure.Caching;

/// <summary>
/// The reads all visitors share, kept in this process for a few seconds, and a little longer while the database does
/// not answer (<see cref="SharedValue{T}"/>). One per host. Each load runs in a scope of its own, because the
/// DbContext of the request that happened to come first is gone when that request ends.
/// ponytail: per replica, no Redis; move to a distributed cache only if replicas multiply.
/// </summary>
public sealed class CatalogueSnapshot : ICatalogueSnapshot
{
    // Prices tick every 15 s, so 5 s is invisible to a visitor.
    private static readonly TimeSpan PricesTtl = TimeSpan.FromSeconds(5);

    // The first price of the last 24 hours hardly changes. Shorter than a tick, so the stream reads it once per tick
    // and the frames of the trades that follow within seconds reuse it.
    private static readonly TimeSpan OpenPricesTtl = TimeSpan.FromSeconds(10);

    // Seed rows, changed only by a migration; an hour merely lets a manual fix in the database show up by itself.
    private static readonly TimeSpan CategoriesTtl = TimeSpan.FromHours(1);

    // How old prices and stock may get while the database does not answer; after that the caller gets the error. A
    // minute covers a restart of Postgres. It is four ticks, which move a price by about half a percent, less than the
    // spread, and while the database is down nobody can move it at all. Nobody trades on it either: the ticker reads
    // its price live. Later than that, an error is more honest than a price nobody can vouch for.
    private static readonly TimeSpan OldestPrices = TimeSpan.FromMinutes(1);

    // Categories only change with a release, so yesterday's are still right.
    private static readonly TimeSpan OldestCategories = TimeSpan.FromDays(1);

    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly SharedValue<ElementList> _elements;
    private readonly SharedValue<IReadOnlyDictionary<string, decimal>> _openPrices;
    private readonly SharedValue<IReadOnlyList<ElementCategory>> _categories;
    private readonly ConcurrentDictionary<ElementSymbol, SharedValue<MarketDay>> _days = new();

    public CatalogueSnapshot(IServiceScopeFactory scopes, TimeProvider clock, ILogger<CatalogueSnapshot> logger)
    {
        _scopes = scopes;
        _clock = clock;
        _logger = logger;
        _elements = Shared("element list", async (reader, token) =>
        {
            var readAt = Now;
            return new ElementList(await reader.AllAsync(token), readAt);
        }, PricesTtl, OldestPrices);
        _openPrices = Shared("list of opening prices", (reader, token) => reader.OpenPricesAsync(DayStart, token), OpenPricesTtl, OldestPrices);
        _categories = Shared("category list", (reader, token) => reader.CategoriesAsync(token), CategoriesTtl, OldestCategories);
    }

    public Task<ElementList> ElementsAsync(CancellationToken ct) => _elements.GetAsync(ct);

    public Task<IReadOnlyDictionary<string, decimal>> OpenPricesAsync(CancellationToken ct) => _openPrices.GetAsync(ct);

    public Task<MarketDay> DayOfAsync(ElementSymbol symbol, CancellationToken ct) =>
        _days.GetOrAdd(symbol, _ => Shared($"day of {symbol}", (reader, token) => reader.DayAsync(symbol, DayStart, token), PricesTtl, OldestPrices)).GetAsync(ct);

    public Task<IReadOnlyList<ElementCategory>> CategoriesAsync(CancellationToken ct) => _categories.GetAsync(ct);

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    private DateTime DayStart => Now - MarketMaker.DayWindow;

    private SharedValue<T> Shared<T>(
        string name, Func<EfElementRepository, CancellationToken, Task<T>> read, TimeSpan timeToLive, TimeSpan oldestServed) =>
        new(name, async token =>
        {
            await using var scope = _scopes.CreateAsyncScope();
            return await read(scope.ServiceProvider.GetRequiredService<EfElementRepository>(), token);
        }, timeToLive, oldestServed, _clock, _logger);
}
