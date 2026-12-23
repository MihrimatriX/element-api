using Element.Services.Element.Core.Application.Ports;
using Element.Services.Element.Core.Domain;

namespace Element.Services.Element.Core.Application;

/// <summary>
/// Use case: read the whole shelf from inventory-service and take it over. It covers what announcements cannot: the
/// first start, symbols whose stock never changed, and an announcement that was lost.
/// </summary>
public sealed class CopyStockShelf(IInventoryShelf inventory, IElementStore elements)
{
    /// <summary>Returns how many elements changed. Throws, and changes nothing, when the shelf cannot be read.</summary>
    public async Task<int> ExecuteAsync(CancellationToken ct = default)
    {
        // Read before the transaction starts, so no row lock ever waits for another service. A level announced in
        // between is newer than this read and stays.
        var shelf = await inventory.ReadAsync(ct);
        return await elements.InTransactionAsync(
            async token => StockCopy.ApplyShelf(await elements.LockAllAsync(token), shelf), ct);
    }
}
