using Element.Services.Element.Core.Application.Ports;
using Element.Services.Element.Core.Domain;
using Element.Services.Element.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace Element.Services.Element.Infrastructure.Persistence;

/// <summary>
/// The catalogue's read-only queries. Nothing is change-tracked. As <see cref="ILiveElements"/> it answers a request
/// directly; the queries over every element or over a whole day are only for
/// <see cref="Caching.CatalogueSnapshot"/>, which shares each answer between all visitors.
/// </summary>
public sealed class EfElementRepository(ElementDbContext context) : ILiveElements
{
    private const int SparklinePoints = 24;

    public Task<ChemicalElement?> FindAsync(ElementSymbol symbol, CancellationToken ct = default) =>
        context.ChemicalElements
            .AsNoTracking()
            .FirstOrDefaultAsync(element => element.Symbol.ToLower() == symbol.Key, ct);

    public async Task<IReadOnlyList<ElementPriceHistory>> NewestPricesAsync(ElementSymbol symbol, int limit, CancellationToken ct = default) =>
        await context.PriceHistories
            .AsNoTracking()
            .Where(point => point.ElementSymbol.ToLower() == symbol.Key)
            .OrderByDescending(point => point.Timestamp)
            .Take(limit)
            .ToListAsync(ct);

    /// <summary>Every element, ordered by atomic number.</summary>
    public async Task<IReadOnlyList<ChemicalElement>> AllAsync(CancellationToken ct = default) =>
        await context.ChemicalElements
            .AsNoTracking()
            .OrderBy(element => element.AtomicNumber)
            .ToListAsync(ct);

    /// <summary>Every category in the order of its id.</summary>
    public async Task<IReadOnlyList<ElementCategory>> CategoriesAsync(CancellationToken ct = default) =>
        await context.Categories
            .AsNoTracking()
            .OrderBy(category => category.Id)
            .ToListAsync(ct);

    /// <summary>
    /// The oldest price recorded since <paramref name="since"/> for every symbol that has one: the starting price of
    /// the 24h change on the market board.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, decimal>> OpenPricesAsync(DateTime since, CancellationToken ct = default)
    {
        // One index seek per element (IX_PriceHistories_lower_ElementSymbol_Timestamp) instead of pulling a day of
        // history (~680k rows) into memory.
        var oldestPrices = await context.ChemicalElements
            .AsNoTracking()
            .Select(element => new
            {
                element.Symbol,
                Price = context.PriceHistories
                    .Where(point => point.ElementSymbol.ToLower() == element.Symbol.ToLower() && point.Timestamp >= since)
                    .OrderBy(point => point.Timestamp)
                    .Select(point => (decimal?)point.Price)
                    .FirstOrDefault()
            })
            .ToListAsync(ct);

        // Filter in memory: a SQL WHERE on Price makes EF repeat the subquery.
        return oldestPrices
            .Where(row => row.Price is not null)
            .ToDictionary(row => row.Symbol, row => row.Price!.Value, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Everything the ticker says about the time since <paramref name="since"/>. The figures are aggregated in SQL: a
    /// day is about 5 800 rows per symbol, and the public ticker used to pull all of them into memory.
    /// </summary>
    public async Task<MarketDay> DayAsync(ElementSymbol symbol, DateTime since, CancellationToken ct = default)
    {
        var window = context.PriceHistories
            .Where(point => point.ElementSymbol.ToLower() == symbol.Key && point.Timestamp >= since);
        var range = await window
            .GroupBy(_ => 1)
            .Select(group => new
            {
                Open = window.OrderBy(point => point.Timestamp).Select(point => (decimal?)point.Price).FirstOrDefault(),
                High = (decimal?)group.Max(point => point.Price),
                Low = (decimal?)group.Min(point => point.Price)
            })
            .FirstOrDefaultAsync(ct);

        var newest = await NewestPricesAsync(symbol, SparklinePoints, ct);
        return new MarketDay(
            range?.Open,
            range?.High,
            range?.Low,
            await VolumeAsync(symbol, since, ct),
            newest.Reverse().Select(point => new PricePoint(point.Timestamp, point.Price)).ToList());
    }

    /// <summary>
    /// Grams traded since <paramref name="since"/>: completed orders and desk sales, plus the Fulfilled rows of the
    /// time when this service still held stock. IX_StockReservations_lower_ElementSymbol_CreatedAt serves it.
    /// </summary>
    private async Task<decimal> VolumeAsync(ElementSymbol symbol, DateTime since, CancellationToken ct) =>
        await context.TradeMarkers
            .Where(marker => marker.ElementSymbol.ToLower() == symbol.Key && marker.CreatedAt >= since)
            .Where(marker => marker.Status == TradeMarkerStatus.Priced
                || marker.Status == TradeMarkerStatus.SoldPriced
                || marker.Status == TradeMarkerStatus.Fulfilled)
            .SumAsync(marker => (decimal?)marker.Quantity, ct) ?? 0m;
}
