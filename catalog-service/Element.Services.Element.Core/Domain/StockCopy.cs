using Element.Services.Element.Core.Entities;

namespace Element.Services.Element.Core.Domain;

/// <summary>
/// Keeps the catalogue's copy of the stock in step with inventory-service, which owns it. Two inputs feed the copy:
/// the levels announced after each stock change, and a read of the whole shelf. Both go through
/// <see cref="ChemicalElement.ApplyStockLevel"/>, so an older level never replaces a newer one, whichever arrives last.
/// </summary>
public static class StockCopy
{
    /// <summary>
    /// Applies announced levels to the elements they name and returns how many elements changed. A level for a
    /// symbol that is not among <paramref name="elements"/> is skipped.
    /// </summary>
    public static int Apply(IReadOnlyCollection<ChemicalElement> elements, IEnumerable<StockLevel> levels)
    {
        var bySymbol = elements.ToDictionary(element => ElementSymbol.Parse(element.Symbol));
        var changed = new HashSet<ChemicalElement>();
        foreach (var level in levels)
        {
            if (bySymbol.TryGetValue(level.Symbol, out var element) && element.ApplyStockLevel(level))
            {
                changed.Add(element);
            }
        }

        return changed.Count;
    }

    /// <summary>
    /// Applies a read of the whole shelf and returns how many elements changed. An element the shelf does not list
    /// is at the default stock; that is applied as version 0 and only replaces a copy that never received a level.
    /// </summary>
    public static int ApplyShelf(IReadOnlyCollection<ChemicalElement> elements, StockShelf shelf)
    {
        var listed = shelf.Levels.Select(level => level.Symbol).ToHashSet();
        var unlisted = elements
            .Select(element => ElementSymbol.Parse(element.Symbol))
            .Where(symbol => !listed.Contains(symbol))
            .Select(symbol => new StockLevel(symbol, shelf.DefaultStockGrams, reservedGrams: 0m, version: 0));

        return Apply(elements, shelf.Levels.Concat(unlisted));
    }
}
