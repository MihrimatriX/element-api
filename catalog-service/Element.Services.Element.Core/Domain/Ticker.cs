using Element.Services.Element.Core.Entities;

namespace Element.Services.Element.Core.Domain;

/// <summary>A price an element had at a moment.</summary>
public readonly record struct PricePoint(DateTime At, decimal Price);

/// <summary>
/// What happened to one element over the last 24 hours: the first, highest and lowest recorded price (null when
/// nothing was recorded), the grams traded, and the newest recorded prices, oldest first.
/// </summary>
public sealed record MarketDay(
    decimal? Open,
    decimal? High,
    decimal? Low,
    decimal VolumeGrams,
    IReadOnlyList<PricePoint> NewestPrices);

/// <summary>One element's price tag: the last price, the quotes a trade with the house gets, and the day behind it.</summary>
public sealed record Ticker(
    string Symbol,
    decimal Last,
    decimal Bid,
    decimal Ask,
    Spread Spread,
    decimal? Change24hPct,
    decimal High24h,
    decimal Low24h,
    MarketDay Day,
    decimal AvailableStock,
    DateTime UpdatedAt)
{
    /// <summary>
    /// The price tag of <paramref name="element"/>. The last price always counts for the high and the low, also when
    /// <paramref name="day"/> has no history or was read a moment before the price moved.
    /// </summary>
    public static Ticker For(ChemicalElement element, MarketDay day, Spread spread, DateTime now)
    {
        var last = element.PricePerGram;
        var (bid, ask) = MarketMaker.Quotes(last, spread);
        return new Ticker(
            element.Symbol,
            last,
            bid,
            ask,
            spread,
            MarketMaker.ChangePct(last, day.Open),
            Math.Max(day.High ?? last, last),
            Math.Min(day.Low ?? last, last),
            day,
            element.AvailableStock,
            now);
    }
}
