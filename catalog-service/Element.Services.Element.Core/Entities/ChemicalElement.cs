using Element.Services.Element.Core.Domain;

namespace Element.Services.Element.Core.Entities;

/// <summary>
/// One periodic-table element as stored in the market database: reference data, Turkish display texts, simulated
/// commerce metadata, the simulated price and a copy of the stock.
/// It is the aggregate for the price: the price changes only through <see cref="RecordTrade"/> and
/// <see cref="Drift"/>, and each change is a <see cref="PriceChanged"/> event. The stock belongs to
/// inventory-service; the copy here changes only through <see cref="ApplyStockLevel"/>. Reference data is set once,
/// when the element is created, and the shop's texts only through <see cref="Describe"/>.
/// </summary>
public sealed class ChemicalElement
{
    private decimal _pricePerGram;
    private decimal _stockWeightGrams;
    private decimal _reservedWeightGrams;
    private long _stockVersion;
    private readonly decimal _marketDepthGrams;
    private string _block = "s";

    public Guid Id { get; init; }
    public string Symbol { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public int AtomicNumber { get; init; }
    public decimal AtomicMass { get; init; }
    public string Category { get; init; } = string.Empty;
    public string Phase { get; init; } = string.Empty;
    public string? Color { get; init; }
    public decimal? Density { get; init; }
    public decimal? MeltingPoint { get; init; }
    public decimal? BoilingPoint { get; init; }
    public string? DiscoveredBy { get; init; }
    public int? YearDiscovered { get; init; }
    public string? ElectronConfiguration { get; init; }
    public int Period { get; init; }
    public int Group { get; init; }

    public string NameTr { get; private set; } = string.Empty;
    public string? Appearance { get; private set; }
    public string? Uses { get; private set; }
    public string Summary { get; private set; } = string.Empty;
    public string ImageUrl { get; private set; } = string.Empty;
    public decimal? Electronegativity { get; private set; }
    public string SellerName { get; private set; } = "Elemental Resmi";
    public decimal Rating { get; private set; } = 4.5m;
    public int ReviewCount { get; private set; }
    public string? Badge { get; private set; }

    /// <summary>The stored block; "s" until <see cref="Describe"/> stores the one <see cref="ResolveBlock"/> gives.</summary>
    public string Block
    {
        get => _block;
        init => _block = value;
    }

    /// <summary>The last price of the simulated market, in KREDI. Never zero or less.</summary>
    public decimal PricePerGram
    {
        get => _pricePerGram;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _pricePerGram = value;
        }
    }

    /// <summary>Grams on the shelf, copied from inventory-service (the seed value until the first copy).</summary>
    public decimal StockWeightGrams
    {
        get => _stockWeightGrams;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _stockWeightGrams = value;
        }
    }

    /// <summary>Grams held for open orders, copied from inventory-service.</summary>
    public decimal ReservedWeightGrams
    {
        get => _reservedWeightGrams;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _reservedWeightGrams = value;
        }
    }

    /// <summary>Version of the inventory-service stock row the copy above was taken from; 0 before the first copy.</summary>
    public long StockVersion => _stockVersion;

    /// <summary>
    /// How deep the simulated market is, in grams: a trade of this size moves the price by the full impact.
    /// It is a property of the price model and belongs to this service. It started as the seeded stock and
    /// does not follow the real shelf, so copying stock from inventory-service does not change how prices move.
    /// </summary>
    public decimal MarketDepthGrams
    {
        get => _marketDepthGrams;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _marketDepthGrams = value;
        }
    }

    /// <summary>Grams that can still be sold: total stock minus grams held for open orders.</summary>
    public decimal AvailableStock => StockWeightGrams - ReservedWeightGrams;

    /// <summary>True when <paramref name="symbol"/> names this element.</summary>
    public bool Is(ElementSymbol symbol) => string.Equals(Symbol, symbol.Key, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Moves the last price after a trade with the house: a purchase pushes it up, a sale down, the more the larger
    /// the trade is against <see cref="MarketDepthGrams"/>, but never by more than <see cref="MarketMaker.ImpactCap"/>.
    /// </summary>
    public PriceChanged RecordTrade(HouseTrade trade, DateTime now)
    {
        ThrowIfOtherElement(trade.Symbol);

        return MoveTo(MarketMaker.NextLast(PricePerGram, trade.Grams, MarketDepthGrams, trade.Side), now);
    }

    /// <summary>
    /// One simulator tick: moves the price by <paramref name="noise"/> (-1 to 1) times
    /// <see cref="MarketMaker.MaxJitter"/>, plus a pull back towards <paramref name="anchorPrice"/>.
    /// Returns null and leaves the price alone when the move would reach the <see cref="MarketMaker.MinimumPrice"/> floor.
    /// </summary>
    public PriceChanged? Drift(decimal? anchorPrice, double noise, DateTime now)
    {
        if (noise is not (>= -1 and <= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(noise), noise, "Noise must be between -1 and 1.");
        }

        var fraction = (decimal)noise * MarketMaker.MaxJitter + PullTowards(anchorPrice);
        var next = MarketMaker.RoundPrice(PricePerGram + PricePerGram * fraction);
        return next > MarketMaker.MinimumPrice ? MoveTo(next, now) : null;
    }

    /// <summary>
    /// Takes a stock level announced by inventory-service and returns true when it changed the copy.
    /// A level older than the stored version is ignored, because events can arrive late, twice or out of order.
    /// The same version is taken again: it carries the same grams, and version 0 is how a row that never
    /// changed (or the default stock of a symbol without a row) replaces the seed value.
    /// </summary>
    public bool ApplyStockLevel(StockLevel level)
    {
        ThrowIfOtherElement(level.Symbol);

        if (level.Version < _stockVersion)
        {
            return false;
        }

        var changed = (_stockWeightGrams, _reservedWeightGrams, _stockVersion) != (level.StockGrams, level.ReservedGrams, level.Version);
        (_stockWeightGrams, _reservedWeightGrams, _stockVersion) = (level.StockGrams, level.ReservedGrams, level.Version);
        return changed;
    }

    /// <summary>Gives the element its texts and shop metadata, and stores the block its position gives.</summary>
    public void Describe(ElementDescription description)
    {
        _block = ResolveBlock();
        NameTr = description.NameTr;
        Summary = description.Summary;
        Appearance = description.Appearance;
        Uses = description.Uses;
        ImageUrl = description.ImageUrl;
        Electronegativity = description.Electronegativity;
        SellerName = description.SellerName;
        Rating = description.Rating;
        ReviewCount = description.ReviewCount;
        Badge = description.Badge;
    }

    /// <summary>
    /// The periodic-table block (s, p, d or f) that follows from group, atomic number and category.
    /// Hydrogen and helium are s-block even though helium sits in group 18.
    /// </summary>
    public string ResolveBlock()
    {
        if (AtomicNumber <= 2 || Group <= 2)
        {
            return "s";
        }

        var isLanthanideOrActinide =
            Category.Contains("lanthanide", StringComparison.OrdinalIgnoreCase) ||
            Category.Contains("actinide", StringComparison.OrdinalIgnoreCase);
        if (isLanthanideOrActinide)
        {
            return "f";
        }

        return Group >= 13 ? "p" : "d";
    }

    /// <summary>
    /// Fraction that pulls the price back towards the anchor. It grows with the logarithm of the gap, so twice too
    /// high and twice too low pull equally hard; without an anchor there is no pull. Added to the random jitter, it
    /// turns an unbounded random walk into one that stays around the anchor.
    /// </summary>
    private decimal PullTowards(decimal? anchorPrice) =>
        anchorPrice is > 0 && PricePerGram > 0
            ? MarketMaker.ReversionPerTick * (decimal)Math.Log((double)(anchorPrice.Value / PricePerGram))
            : 0m;

    private PriceChanged MoveTo(decimal price, DateTime now)
    {
        _pricePerGram = price;
        return new PriceChanged(Symbol, price, now);
    }

    private void ThrowIfOtherElement(ElementSymbol symbol)
    {
        if (!Is(symbol))
        {
            throw new ArgumentException($"'{symbol}' was meant for another element than {Symbol}.", nameof(symbol));
        }
    }
}

/// <summary>The texts and simulated shop metadata of one element, given to it by <see cref="ChemicalElement.Describe"/>.</summary>
public sealed record ElementDescription(
    string NameTr,
    string Summary,
    string? Appearance,
    string? Uses,
    string ImageUrl,
    decimal? Electronegativity,
    string SellerName,
    decimal Rating,
    int ReviewCount,
    string? Badge);
