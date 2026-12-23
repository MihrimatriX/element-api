using Element.Services.Element.Core.Domain;

namespace Element.Services.Element.Core.Entities;

/// <summary>
/// The note that a trade with the house has already moved the price. One row per order id (or, for a desk sale, per
/// broker message id), so the price moves at most once per completed order or sale: a replayed message, or the saga
/// sending the same order again under a new message id, finds the marker and is ignored. Its grams are also the
/// ticker's volume. The table is still called StockReservations, from the time this service also held stock.
/// </summary>
public sealed class TradeMarker
{
    /// <summary>For EF Core; new markers come from <see cref="For"/>.</summary>
    private TradeMarker()
    {
    }

    public Guid OrderId { get; private init; }
    public string ElementSymbol { get; private init; } = string.Empty;
    public decimal Quantity { get; private init; }
    public TradeMarkerStatus Status { get; private set; }
    public DateTime CreatedAt { get; private init; }

    /// <summary>True once the price was moved for this order or sale (a legacy Fulfilled order counts too).</summary>
    public bool IsPriced => Status is TradeMarkerStatus.Priced or TradeMarkerStatus.SoldPriced or TradeMarkerStatus.Fulfilled;

    /// <summary>The marker of a trade that moves the price of <paramref name="element"/> now.</summary>
    public static TradeMarker For(HouseTrade trade, ChemicalElement element, DateTime now) => new()
    {
        OrderId = trade.Id,
        ElementSymbol = element.Symbol,
        Quantity = trade.Grams,
        Status = trade.Side == TradeSide.Buy ? TradeMarkerStatus.Priced : TradeMarkerStatus.SoldPriced,
        CreatedAt = now,
    };

    /// <summary>Marks a legacy (Reserved/Released) row as priced; a second price move for the same order is a bug.</summary>
    public void MarkPriced()
    {
        if (IsPriced)
        {
            throw new InvalidOperationException($"The price was already moved for order {OrderId}.");
        }

        Status = TradeMarkerStatus.Priced;
    }
}

/// <summary>The states of a <see cref="TradeMarker"/>; the database stores the names as text.</summary>
public enum TradeMarkerStatus
{
    /// <summary>Legacy: grams were held for an open order.</summary>
    Reserved,

    /// <summary>Legacy: the order was cancelled and the held grams were given back.</summary>
    Released,

    /// <summary>Legacy: the order shipped and the grams left the stock.</summary>
    Fulfilled,

    /// <summary>The price already went up for this completed order.</summary>
    Priced,

    /// <summary>The price already went down for this desk sale.</summary>
    SoldPriced
}
