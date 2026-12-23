using Element.Services.Element.Core.Entities;

namespace Element.Services.Element.Core.Domain;

/// <summary>
/// One element on the market board: last price, its change over the day, the quotes around it and what can be sold.
/// The fields and their order are the JSON clients of <c>/api/v1/market</c> receive; keep them stable.
/// </summary>
public sealed record BoardRow(
    string Symbol,
    decimal Last,
    decimal? Change24hPct,
    decimal Bid,
    decimal Ask,
    decimal AvailableStock,
    string Currency,
    string PriceSource,
    DateTime UpdatedAt)
{
    /// <summary>
    /// The row of <paramref name="element"/> as read at <paramref name="readAt"/>. Without an
    /// <paramref name="openPrice"/> (no price in the last 24 hours) the change is unknown, not zero.
    /// </summary>
    public static BoardRow For(ChemicalElement element, decimal? openPrice, Spread spread, DateTime readAt)
    {
        var (bid, ask) = MarketMaker.Quotes(element.PricePerGram, spread);
        return new BoardRow(
            element.Symbol,
            element.PricePerGram,
            MarketMaker.ChangePct(element.PricePerGram, openPrice),
            bid,
            ask,
            element.AvailableStock,
            MarketMaker.Currency,
            MarketMaker.SimulatedPriceSource,
            readAt);
    }
}
