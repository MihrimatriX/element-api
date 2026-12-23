using Element.Services.Element.Core.Domain;

namespace Element.Services.Element.Core.Entities;

/// <summary>
/// One recorded price point of an element; feeds price history, sparkline and 24h change. Written once per
/// <see cref="PriceChanged"/> and never changed. The fields are the JSON of <c>GET /api/v1/elements/{symbol}/history</c>.
/// </summary>
public sealed class ElementPriceHistory
{
    public Guid Id { get; init; }
    public string ElementSymbol { get; init; } = string.Empty;
    public decimal Price { get; init; }
    public DateTime Timestamp { get; init; }

    /// <summary>The history point of a price change.</summary>
    public static ElementPriceHistory Of(PriceChanged change) => new()
    {
        Id = Guid.NewGuid(),
        ElementSymbol = change.Symbol,
        Price = change.Price,
        Timestamp = change.At,
    };
}
