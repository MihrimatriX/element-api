using Element.Services.Element.Core.Domain;
using Element.Services.Element.Core.Entities;

namespace Element.Services.Element.Core.Application.Ports;

/// <summary>
/// Reads that must show the row as it is now. order-service and wallet-service price a trade from the ticker, so its
/// last price must never come from a copy.
/// </summary>
public interface ILiveElements
{
    /// <summary>One element as stored right now; null when the catalogue has no such symbol.</summary>
    Task<ChemicalElement?> FindAsync(ElementSymbol symbol, CancellationToken ct);

    /// <summary>The newest <paramref name="limit"/> price points of a symbol, newest first.</summary>
    Task<IReadOnlyList<ElementPriceHistory>> NewestPricesAsync(ElementSymbol symbol, int limit, CancellationToken ct);
}
