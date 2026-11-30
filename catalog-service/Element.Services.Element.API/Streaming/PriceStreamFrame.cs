using System.Text.Json;
using Element.Services.Element.Core.Domain;
using Element.Shared.Events;

namespace Element.Services.Element.API.Streaming;

/// <summary>
/// One <c>prices</c> event of <c>GET /api/v1/market/stream</c>: the prices that changed together, each with
/// the same quote fields as a row of <c>GET /api/v1/market/board</c> (stock is not part of the stream).
/// </summary>
public sealed record PriceStreamFrame(DateTime ChangedAt, IReadOnlyList<PriceStreamQuote> Prices)
{
    /// <summary>
    /// Builds the frame for a price event: bid and ask from the spread, and the 24h change against
    /// <paramref name="openPrices"/> (null for a symbol with no price in the window).
    /// </summary>
    public static PriceStreamFrame From(
        ElementPricesChangedEvent message,
        IReadOnlyDictionary<string, decimal> openPrices,
        decimal spreadPct)
    {
        var quotes = (message.Prices ?? [])
            .Where(item => !string.IsNullOrWhiteSpace(item.Symbol))
            .Select(item =>
            {
                decimal? openPrice = openPrices.TryGetValue(item.Symbol, out var price) ? price : null;
                var (bid, ask) = MarketMaker.Quotes(item.Price, spreadPct);
                return new PriceStreamQuote(item.Symbol, item.Price, MarketMaker.ChangePct(item.Price, openPrice), bid, ask);
            })
            .ToList();
        return new PriceStreamFrame(message.ChangedAt, quotes);
    }

    /// <summary>The frame as the JSON text every connection receives (camelCase, like the REST answers).</summary>
    public string ToJson() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);
}

/// <summary>One element's quote inside a <see cref="PriceStreamFrame"/>.</summary>
public sealed record PriceStreamQuote(string Symbol, decimal Last, decimal? Change24hPct, decimal Bid, decimal Ask);
