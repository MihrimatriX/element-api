using Element.Services.Element.Core.Application.Ports;
using Element.Services.Element.Core.Domain;

namespace Element.Services.Element.Core.Application;

/// <summary>What the API can ask about the simulated market: the whole board, the biggest movers, one element's ticker.</summary>
public sealed class MarketQueries(ICatalogueSnapshot snapshot, ILiveElements live, Spread spread, TimeProvider clock)
{
    /// <summary>One row per element, by atomic number. <see cref="BoardRow.UpdatedAt"/> is when the prices were read.</summary>
    public async Task<IReadOnlyList<BoardRow>> BoardAsync(CancellationToken ct = default)
    {
        // Both at once: each may wait a second for a slow database, and that should not add up.
        var readList = snapshot.ElementsAsync(ct);
        var readOpenPrices = snapshot.OpenPricesAsync(ct);
        await Task.WhenAll(readList, readOpenPrices);
        var (list, openPrices) = (await readList, await readOpenPrices);
        return list.Elements
            .Select(element => BoardRow.For(
                element,
                openPrices.TryGetValue(element.Symbol, out var openPrice) ? openPrice : null,
                spread,
                list.ReadAt))
            .ToList();
    }

    /// <summary>The rows with the largest change over the day, up or down; rows without a known change are left out.</summary>
    public async Task<IReadOnlyList<BoardRow>> MoversAsync(int limit, CancellationToken ct = default) =>
        (await BoardAsync(ct))
            .Where(row => row.Change24hPct is not null)
            .OrderByDescending(row => Math.Abs(row.Change24hPct!.Value))
            .Take(limit)
            .ToList();

    /// <summary>
    /// The ticker of one element, or null when there is no such symbol. The last price, its quotes and the stock are
    /// read live, because trades are priced from them; the figures over 24 hours are shared for a few seconds.
    /// </summary>
    public async Task<Ticker?> TickerAsync(string symbol, CancellationToken ct = default)
    {
        if (!ElementSymbol.TryParse(symbol, out var parsed) || await live.FindAsync(parsed, ct) is not { } element)
        {
            return null;
        }

        var day = await snapshot.DayOfAsync(parsed, ct);
        return Ticker.For(element, day, spread, clock.GetUtcNow().UtcDateTime);
    }
}
