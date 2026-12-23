using Element.Services.Element.Core.Application.Ports;
using Element.Services.Element.Core.Domain;
using Element.Services.Element.Core.Entities;

namespace Element.Services.Element.Core.Application;

/// <summary>
/// What the API can ask about elements and categories. Symbols and slugs come in as the caller typed them. Everything
/// is answered from the shared snapshot except one element on its own and its price history, which are read live.
/// </summary>
public sealed class CatalogueQueries(ICatalogueSnapshot snapshot, ILiveElements live)
{
    /// <summary>The elements that pass the filter, in its order.</summary>
    public async Task<IReadOnlyList<ChemicalElement>> ListAsync(ElementFilter filter, CancellationToken ct = default) =>
        ElementAnalytics.Query(await AllAsync(ct), filter);

    /// <summary>One element as stored right now; null when there is no such symbol.</summary>
    public async Task<ChemicalElement?> FindAsync(string symbol, CancellationToken ct = default) =>
        ElementSymbol.TryParse(symbol, out var parsed) ? await live.FindAsync(parsed, ct) : null;

    /// <summary>Any element; null only when the catalogue is empty.</summary>
    public async Task<ChemicalElement?> RandomAsync(CancellationToken ct = default)
    {
        var all = await AllAsync(ct);
        return all.Count == 0 ? null : all[Random.Shared.Next(all.Count)];
    }

    /// <summary>The elements with these symbols in the caller's order; unknown symbols are dropped.</summary>
    public async Task<IReadOnlyList<ChemicalElement>> ManyAsync(IEnumerable<string> symbols, CancellationToken ct = default)
    {
        var all = await AllAsync(ct);
        return symbols.Select(symbol => Pick(all, symbol)).OfType<ChemicalElement>().ToList();
    }

    /// <summary>The cells around an element in the periodic table; null when there is no such symbol.</summary>
    public async Task<IReadOnlyList<ChemicalElement>?> NeighborsAsync(string symbol, CancellationToken ct = default)
    {
        var all = await AllAsync(ct);
        return Pick(all, symbol) is { } element ? ElementAnalytics.Neighbors(all, element) : null;
    }

    /// <summary>The <paramref name="count"/> nearest elements of the same category; null when there is no such symbol.</summary>
    public async Task<IReadOnlyList<ChemicalElement>?> RelatedAsync(string symbol, int count, CancellationToken ct = default)
    {
        var all = await AllAsync(ct);
        return Pick(all, symbol) is { } element ? ElementAnalytics.Related(all, element, count) : null;
    }

    /// <summary>The newest price points, newest first; empty for a symbol without history, also an unknown one.</summary>
    public async Task<IReadOnlyList<ElementPriceHistory>> HistoryAsync(string symbol, int limit, CancellationToken ct = default) =>
        ElementSymbol.TryParse(symbol, out var parsed) ? await live.NewestPricesAsync(parsed, limit, ct) : [];

    /// <summary>Figures over the elements that pass the filter.</summary>
    public async Task<ElementStatistics> StatisticsAsync(ElementFilter filter, CancellationToken ct = default) =>
        ElementAnalytics.ComputeStatistics(await ListAsync(filter, ct));

    public Task<IReadOnlyList<ElementCategory>> CategoriesAsync(CancellationToken ct = default) => snapshot.CategoriesAsync(ct);

    /// <summary>The category with this slug (any case); null when there is none.</summary>
    public async Task<ElementCategory?> FindCategoryAsync(string slug, CancellationToken ct = default) =>
        (await snapshot.CategoriesAsync(ct)).FirstOrDefault(category =>
            string.Equals(category.Slug, slug, StringComparison.OrdinalIgnoreCase));

    /// <summary>The elements of one category by atomic number. Elements store the category name as text, so the match is by name.</summary>
    public async Task<IReadOnlyList<ChemicalElement>> InCategoryAsync(ElementCategory category, CancellationToken ct = default) =>
        (await AllAsync(ct))
            .Where(element => string.Equals(element.Category, category.Name, StringComparison.OrdinalIgnoreCase))
            .ToList();

    private async Task<IReadOnlyList<ChemicalElement>> AllAsync(CancellationToken ct) => (await snapshot.ElementsAsync(ct)).Elements;

    private static ChemicalElement? Pick(IReadOnlyList<ChemicalElement> all, string symbol) =>
        ElementSymbol.TryParse(symbol, out var parsed)
            ? all.FirstOrDefault(element => element.Is(parsed))
            : null;
}
