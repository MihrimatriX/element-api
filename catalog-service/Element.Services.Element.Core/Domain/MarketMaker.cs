namespace Element.Services.Element.Core.Domain;

/// <summary>
/// The rules of the simulated KREDI market in numbers: how far a trade moves the last price, how far the simulator
/// may move it, and how bid, ask and the day's change follow from it. Elements apply the moves themselves
/// (<see cref="Entities.ChemicalElement"/>); nothing here has state.
/// </summary>
public static class MarketMaker
{
    /// <summary>Price impact per unit of "traded grams / market depth".</summary>
    public const decimal ImpactK = 0.04m;

    /// <summary>Largest price move a single trade may cause (3%).</summary>
    public const decimal ImpactCap = 0.03m;

    /// <summary>Largest random move of one simulator tick (±0.4%), small enough for house trades to stay visible.</summary>
    public const decimal MaxJitter = 0.004m;

    /// <summary>
    /// Share of the (logarithmic) way back to the seeded price that each tick adds to the jitter. Jitter alone is a
    /// random walk: about 17% a day, with no way back. After weeks of uptime prices had no relation to their seeds
    /// and cheap elements froze at values too small for a 4-decimal tick. 0.1% per tick keeps an element within
    /// roughly ±10% of its seed, while a house trade still shows for a few hours (half-life about 3 h).
    /// </summary>
    public const decimal ReversionPerTick = 0.001m;

    /// <summary>Prices never drop below this floor so a symbol can never become free.</summary>
    public const decimal MinimumPrice = 0.0001m;

    /// <summary>Length of the window behind every "24h" figure: change, high, low and volume.</summary>
    public static readonly TimeSpan DayWindow = TimeSpan.FromHours(24);

    /// <summary>Display currency of every simulated price.</summary>
    public const string Currency = "KREDI";

    /// <summary>Tells API clients that prices come from the simulator, not a real exchange.</summary>
    public const string SimulatedPriceSource = "simulation";

    private const int PriceDecimals = 4;

    /// <summary>
    /// Returns the new last price after a trade of <paramref name="grams"/>: buys push the price up,
    /// sells push it down, proportionally to the trade size versus the market depth.
    /// </summary>
    public static decimal NextLast(decimal last, decimal grams, decimal depthGrams, TradeSide side)
    {
        if (last <= 0)
        {
            return MinimumPrice;
        }

        var depth = depthGrams > 0 ? depthGrams : grams;
        if (depth <= 0)
        {
            return Math.Max(MinimumPrice, last);
        }

        var impact = Math.Min(ImpactCap, ImpactK * (grams / depth));
        var nextPrice = side switch
        {
            TradeSide.Buy => last * (1 + impact),
            TradeSide.Sell => last * (1 - impact),
            _ => throw new ArgumentOutOfRangeException(nameof(side), side, "Unknown trade side.")
        };

        return Math.Max(MinimumPrice, RoundPrice(nextPrice));
    }

    /// <summary>Builds the bid and ask quotes around the last price using the given spread.</summary>
    public static (decimal Bid, decimal Ask) Quotes(decimal last, Spread spread) =>
        (RoundPrice(last * (1 - spread.Fraction)), RoundPrice(last * (1 + spread.Fraction)));

    /// <summary>Percentage change from <paramref name="first"/> to <paramref name="last"/>; null when there is no usable start price.</summary>
    public static decimal? ChangePct(decimal last, decimal? first)
    {
        if (first is null or 0)
        {
            return null;
        }

        var change = (last - first.Value) / first.Value * 100m;
        return Math.Round(change, PriceDecimals);
    }

    /// <summary>A price as it is stored and shown: four decimals.</summary>
    public static decimal RoundPrice(decimal price) => Math.Round(price, PriceDecimals);
}
