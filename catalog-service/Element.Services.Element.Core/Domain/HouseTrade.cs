namespace Element.Services.Element.Core.Domain;

/// <summary>Which way a trade with the house goes, seen from the customer.</summary>
public enum TradeSide
{
    /// <summary>A customer bought from the house: demand, the price goes up.</summary>
    Buy,

    /// <summary>A customer sold to the house: supply, the price goes down.</summary>
    Sell
}

/// <summary>
/// A finished trade between a customer and the house: a completed order or a desk sale. It moves the price of its
/// element once, and <see cref="Id"/> is what makes "once" checkable. Grams are always positive.
/// </summary>
public sealed record HouseTrade
{
    private HouseTrade(Guid id, ElementSymbol symbol, decimal grams, TradeSide side)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(grams);
        Id = id;
        Symbol = symbol;
        Grams = grams;
        Side = side;
    }

    /// <summary>The order id, or for a desk sale the id of the message that announced it (the sale has no id of its own).</summary>
    public Guid Id { get; }

    public ElementSymbol Symbol { get; }
    public decimal Grams { get; }
    public TradeSide Side { get; }

    /// <summary>A customer's order that was delivered.</summary>
    public static HouseTrade ForCompletedOrder(Guid orderId, ElementSymbol symbol, decimal grams) =>
        new(orderId, symbol, grams, TradeSide.Buy);

    /// <summary>Grams a customer sold back to the house.</summary>
    public static HouseTrade ForDeskSale(Guid saleId, ElementSymbol symbol, decimal grams) =>
        new(saleId, symbol, grams, TradeSide.Sell);
}
