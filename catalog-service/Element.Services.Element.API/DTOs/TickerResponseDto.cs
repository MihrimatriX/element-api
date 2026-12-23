using Element.Services.Element.Core.Domain;

namespace Element.Services.Element.API.DTOs;

/// <summary>One point of the ticker's sparkline.</summary>
public sealed record SparklinePointDto(DateTime T, decimal Price);

/// <summary>
/// The public ticker of one element. The order of the fields is the JSON order clients see; order-service and
/// wallet-service read <c>last</c>, <c>bid</c> and <c>ask</c> from it.
/// </summary>
public sealed record TickerResponseDto(
    string Symbol,
    decimal Last,
    decimal Bid,
    decimal Ask,
    decimal SpreadPct,
    decimal? Change24hPct,
    decimal High24h,
    decimal Low24h,
    decimal Volume24hGrams,
    IReadOnlyList<SparklinePointDto> Sparkline,
    decimal AvailableStock,
    string Currency,
    string PriceSource,
    DateTime UpdatedAt)
{
    public static TickerResponseDto From(Ticker ticker) => new(
        ticker.Symbol,
        ticker.Last,
        ticker.Bid,
        ticker.Ask,
        ticker.Spread.Fraction,
        ticker.Change24hPct,
        ticker.High24h,
        ticker.Low24h,
        ticker.Day.VolumeGrams,
        ticker.Day.NewestPrices.Select(point => new SparklinePointDto(point.At, point.Price)).ToList(),
        ticker.AvailableStock,
        MarketMaker.Currency,
        MarketMaker.SimulatedPriceSource,
        ticker.UpdatedAt);
}
