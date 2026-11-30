using Element.Services.Element.Core.Domain;

namespace Element.Services.Element.Core.Entities;

/// <summary>
/// One periodic-table element as stored in the market database: reference data,
/// Turkish display texts, simulated commerce metadata, the simulated price and a copy of the stock.
/// It is the aggregate for the price: every price move goes through <see cref="RecordTrade"/> or <see cref="Tick"/>.
/// The stock belongs to inventory-service; the copy here changes only through <see cref="ApplyStockLevel"/>.
/// </summary>
public class ChemicalElement
{
    public Guid Id { get; set; }
    public string Symbol { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string NameTr { get; set; } = string.Empty;
    public int AtomicNumber { get; set; }
    public decimal AtomicMass { get; set; }
    public string Category { get; set; } = string.Empty;
    public string Phase { get; set; } = string.Empty;
    public string? Color { get; set; }
    public decimal? Density { get; set; }
    public decimal? MeltingPoint { get; set; }
    public decimal? BoilingPoint { get; set; }
    public string? DiscoveredBy { get; set; }
    public int? YearDiscovered { get; set; }
    public string? ElectronConfiguration { get; set; }
    public int Period { get; set; }
    public int Group { get; set; }
    public string Block { get; set; } = "s";
    public decimal? Electronegativity { get; set; }
    public string? Appearance { get; set; }
    public string? Uses { get; set; }
    public string Summary { get; set; } = string.Empty;
    public string ImageUrl { get; set; } = string.Empty;
    public string SellerName { get; set; } = "Elemental Resmi";
    public decimal Rating { get; set; } = 4.5m;
    public int ReviewCount { get; set; }
    public string? Badge { get; set; }
    public decimal PricePerGram { get; set; }
    /// <summary>Grams on the shelf, copied from inventory-service (the seed value until the first copy).</summary>
    public decimal StockWeightGrams { get; set; }

    /// <summary>Grams held for open orders, copied from inventory-service.</summary>
    public decimal ReservedWeightGrams { get; set; }

    /// <summary>Version of the inventory-service stock row the copy above was taken from; 0 before the first copy.</summary>
    public long StockVersion { get; set; }

    /// <summary>
    /// How deep the simulated market is, in grams: a trade of this size moves the price by the full impact.
    /// It is a property of the price model and belongs to this service. It started as the seeded stock and
    /// does not follow the real shelf, so copying stock from inventory-service does not change how prices move.
    /// </summary>
    public decimal MarketDepthGrams { get; set; }

    /// <summary>Grams that can still be sold: total stock minus grams held for open orders.</summary>
    public decimal AvailableStock => StockWeightGrams - ReservedWeightGrams;

    /// <summary>
    /// Takes a stock level announced by inventory-service and returns true when it changed the copy.
    /// A level older than the stored version is ignored, because events can arrive late, twice or out of order.
    /// The same version is taken again: it carries the same grams, and version 0 is how a row that never
    /// changed (or the default stock of a symbol without a row) replaces the seed value.
    /// </summary>
    public bool ApplyStockLevel(decimal stockGrams, decimal reservedGrams, long version)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(stockGrams);
        ArgumentOutOfRangeException.ThrowIfNegative(reservedGrams);

        if (version < StockVersion)
        {
            return false;
        }

        var changed = StockWeightGrams != stockGrams || ReservedWeightGrams != reservedGrams || StockVersion != version;
        StockWeightGrams = stockGrams;
        ReservedWeightGrams = reservedGrams;
        StockVersion = version;
        return changed;
    }

    /// <summary>
    /// Moves the last price after a house trade of <paramref name="grams"/> (a buy pushes it up, a sell down)
    /// and returns the new history point. The depth is <see cref="MarketDepthGrams"/>, or the trade itself when it is larger.
    /// </summary>
    public ElementPriceHistory RecordTrade(decimal grams, bool buy, DateTime now)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(grams);

        var depth = Math.Max(MarketDepthGrams, grams);
        PricePerGram = MarketMaker.NextLast(PricePerGram, grams, depth, buy);
        return PricePoint(now);
    }

    /// <summary>
    /// Simulator tick: moves the price by <paramref name="fraction"/> (0.004 = +0.4%), rounded to 4 decimals.
    /// Returns null and leaves the price alone when the move would reach the <see cref="MarketMaker.MinimumPrice"/> floor.
    /// </summary>
    public ElementPriceHistory? Tick(decimal fraction, DateTime now)
    {
        var next = Math.Round(PricePerGram + PricePerGram * fraction, 4);
        if (next <= MarketMaker.MinimumPrice)
        {
            return null;
        }

        PricePerGram = next;
        return PricePoint(now);
    }

    /// <summary>
    /// Fraction that pulls the price back toward <paramref name="anchorPrice"/>: <paramref name="strength"/> times the
    /// logarithmic gap, so being 2x too high and 2x too low pull equally hard. Zero when either price is not positive.
    /// Added to the simulator's random jitter, it turns an unbounded random walk into one that stays around the anchor.
    /// </summary>
    public decimal PullToward(decimal anchorPrice, decimal strength)
    {
        if (anchorPrice <= 0 || PricePerGram <= 0)
        {
            return 0m;
        }

        return strength * (decimal)Math.Log((double)(anchorPrice / PricePerGram));
    }

    private ElementPriceHistory PricePoint(DateTime now) => new()
    {
        Id = Guid.NewGuid(),
        ElementSymbol = Symbol,
        Price = PricePerGram,
        Timestamp = now,
    };
}
