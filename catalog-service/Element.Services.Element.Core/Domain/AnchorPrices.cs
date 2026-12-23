namespace Element.Services.Element.Core.Domain;

/// <summary>
/// The price each element was given when the market opened. The simulator drifts around these, and they never change
/// while the service runs.
/// ponytail: they are the seed prices; store an anchor column if they ever need changing at runtime.
/// </summary>
public sealed class AnchorPrices
{
    private readonly IReadOnlyDictionary<string, decimal> _bySymbol;

    public AnchorPrices(IReadOnlyDictionary<string, decimal> bySymbol) => _bySymbol = bySymbol;

    /// <summary>The anchor of an element, or null when it has none: such an element is not pulled anywhere.</summary>
    public decimal? Of(string symbol) => _bySymbol.TryGetValue(symbol, out var price) ? price : null;
}
