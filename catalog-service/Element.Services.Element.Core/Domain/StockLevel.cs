namespace Element.Services.Element.Core.Domain;

/// <summary>
/// One symbol's shelf as inventory-service reports it: total grams, grams held for open orders and the version of
/// its row. Neither the grams nor the version can be negative.
/// </summary>
public sealed record StockLevel
{
    public StockLevel(ElementSymbol symbol, decimal stockGrams, decimal reservedGrams, long version)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(stockGrams);
        ArgumentOutOfRangeException.ThrowIfNegative(reservedGrams);
        ArgumentOutOfRangeException.ThrowIfNegative(version);
        Symbol = symbol;
        StockGrams = stockGrams;
        ReservedGrams = reservedGrams;
        Version = version;
    }

    public ElementSymbol Symbol { get; }
    public decimal StockGrams { get; }
    public decimal ReservedGrams { get; }
    public long Version { get; }
}

/// <summary>
/// The whole shelf at one moment. inventory-service creates a stock row on a symbol's first order or sale; every
/// symbol without one is at <paramref name="DefaultStockGrams"/> with nothing reserved.
/// </summary>
public sealed record StockShelf(decimal DefaultStockGrams, IReadOnlyList<StockLevel> Levels);
