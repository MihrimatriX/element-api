using Element.Services.Element.Core.Entities;

namespace Element.Services.Element.Core.Domain;

/// <summary>One symbol's shelf as inventory-service reports it: total grams, grams held for open orders, row version.</summary>
public readonly record struct StockLevel(string Symbol, decimal StockGrams, decimal ReservedGrams, long Version);

/// <summary>
/// Keeps the catalogue's copy of the stock in step with inventory-service, which owns it. Two inputs feed the copy:
/// the levels announced after each stock change, and a read of the whole shelf. Both go through
/// <see cref="ChemicalElement.ApplyStockLevel"/>, so an older level never replaces a newer one, whichever arrives last.
/// </summary>
public static class StockCopy
{
    /// <summary>
    /// Applies announced levels to the elements they name (symbols match without regard to case) and returns how
    /// many elements changed. A level for a symbol that is not among <paramref name="elements"/> is skipped.
    /// </summary>
    public static int Apply(IReadOnlyCollection<ChemicalElement> elements, IEnumerable<StockLevel> levels)
    {
        var bySymbol = elements.ToDictionary(element => element.Symbol, StringComparer.OrdinalIgnoreCase);
        var changed = new HashSet<ChemicalElement>();
        foreach (var level in levels)
        {
            if (bySymbol.TryGetValue(level.Symbol, out var element)
                && element.ApplyStockLevel(level.StockGrams, level.ReservedGrams, level.Version))
            {
                changed.Add(element);
            }
        }

        return changed.Count;
    }

    /// <summary>
    /// Applies a read of the whole shelf and returns how many elements changed. inventory-service creates a stock
    /// row on a symbol's first order or sale, so an element missing from <paramref name="levels"/> is at the
    /// default stock with nothing reserved; that is applied as version 0 and only replaces a copy that never
    /// received a level.
    /// </summary>
    public static int ApplyShelf(IReadOnlyCollection<ChemicalElement> elements, IReadOnlyCollection<StockLevel> levels, decimal defaultStockGrams)
    {
        var listed = levels.Select(level => level.Symbol).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unlisted = elements
            .Where(element => !listed.Contains(element.Symbol))
            .Select(element => new StockLevel(element.Symbol, defaultStockGrams, ReservedGrams: 0m, Version: 0));

        return Apply(elements, levels.Concat(unlisted));
    }
}
