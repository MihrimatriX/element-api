using Element.Services.Element.Core.Domain;
using Element.Shared.Events;

namespace Element.Services.Element.Infrastructure.Inventory;

/// <summary>
/// Turns inventory-service's words into the catalogue's own, for the levels it announces and for the shelf it lists.
/// Items whose symbol cannot be an element are left out: this catalogue could never show them.
/// </summary>
public static class StockLevelTranslator
{
    public static IReadOnlyList<StockLevel> Translate(IEnumerable<StockLevelItem>? items)
    {
        var levels = new List<StockLevel>();
        foreach (var item in items ?? [])
        {
            if (ElementSymbol.TryParse(item.Symbol, out var symbol))
            {
                levels.Add(new StockLevel(symbol, item.StockGrams, item.ReservedGrams, item.Version));
            }
        }

        return levels;
    }
}
