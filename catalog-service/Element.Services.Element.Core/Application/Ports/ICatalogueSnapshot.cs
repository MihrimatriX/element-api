using Element.Services.Element.Core.Domain;
using Element.Services.Element.Core.Entities;

namespace Element.Services.Element.Core.Application.Ports;

/// <summary>Every element, ordered by atomic number, as the database had them at <paramref name="ReadAt"/>.</summary>
public sealed record ElementList(IReadOnlyList<ChemicalElement> Elements, DateTime ReadAt);

/// <summary>
/// Reads every visitor shares for a few seconds. The API is anonymous, so the number of callers has no limit; the
/// number of database reads must not follow it. Good enough to look at, not to trade on: see <see cref="ILiveElements"/>.
/// The values are shared between requests: read them, never change them.
/// </summary>
public interface ICatalogueSnapshot
{
    Task<ElementList> ElementsAsync(CancellationToken ct);

    /// <summary>The oldest price of the last 24 hours per symbol; a symbol without one is missing.</summary>
    Task<IReadOnlyDictionary<string, decimal>> OpenPricesAsync(CancellationToken ct);

    /// <summary>The last 24 hours of one element. Ask only for elements that exist: each symbol is remembered.</summary>
    Task<MarketDay> DayOfAsync(ElementSymbol symbol, CancellationToken ct);

    /// <summary>Every category in the order of its id.</summary>
    Task<IReadOnlyList<ElementCategory>> CategoriesAsync(CancellationToken ct);
}
