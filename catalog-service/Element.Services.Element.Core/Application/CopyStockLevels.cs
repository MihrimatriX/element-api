using Element.Services.Element.Core.Application.Ports;
using Element.Services.Element.Core.Domain;

namespace Element.Services.Element.Core.Application;

/// <summary>
/// Use case: take the stock levels inventory-service announced after a change into the elements they name. Levels
/// may arrive late, twice or out of order; <see cref="StockCopy"/> keeps the newest of each.
/// </summary>
public sealed class CopyStockLevels(IElementStore elements)
{
    /// <summary>Returns how many elements changed; levels for unknown symbols are skipped.</summary>
    public async Task<int> ExecuteAsync(IReadOnlyCollection<StockLevel> levels, CancellationToken ct = default)
    {
        if (levels.Count == 0)
        {
            return 0;
        }

        return await elements.InTransactionAsync(async token =>
        {
            var named = await elements.LockAsync(levels.Select(level => level.Symbol).ToHashSet(), token);
            return StockCopy.Apply(named, levels);
        }, ct);
    }
}
