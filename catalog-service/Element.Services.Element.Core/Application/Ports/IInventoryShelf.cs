using Element.Services.Element.Core.Domain;

namespace Element.Services.Element.Core.Application.Ports;

/// <summary>inventory-service, seen from here: the owner of the stock this service shows a copy of.</summary>
public interface IInventoryShelf
{
    /// <summary>Reads the whole shelf. Throws when inventory-service cannot be reached or its answer makes no sense.</summary>
    Task<StockShelf> ReadAsync(CancellationToken ct);
}
