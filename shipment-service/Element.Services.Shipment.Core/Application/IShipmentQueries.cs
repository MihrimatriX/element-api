using Element.Services.Shipment.Core.Domain;

namespace Element.Services.Shipment.Core.Application;

/// <summary>
/// Port: the read side. It answers from the stored rows without building the aggregate, because reading decides
/// nothing and must also show a row that an older version wrote.
/// </summary>
public interface IShipmentQueries
{
    Task<ShipmentPage> SearchAsync(ShipmentSearch search, CancellationToken ct);

    Task<ShipmentView?> FindAsync(Guid id, CancellationToken ct);

    /// <summary>
    /// The shipment with this tracking number, if it belongs to <paramref name="customerId"/>. The owner is part
    /// of the lookup, so somebody else's number and an unknown one give the same answer.
    /// </summary>
    Task<ShipmentView?> FindOwnAsync(string trackingNumber, Guid customerId, CancellationToken ct);
}

/// <summary>One shipment as the API answers it: the property names and their order are the JSON contract.</summary>
public sealed record ShipmentView(
    Guid Id,
    Guid OrderId,
    string CustomerId,
    string ElementSymbol,
    decimal Quantity,
    string Status,
    string? TrackingNumber,
    DateTime CreatedAt,
    DateTime? DispatchedAt)
{
    /// <summary>Whether <paramref name="Status"/> is "Shipped". Part of the JSON of every shipment, in the search results too; it is not stored.</summary>
    public bool IsShipped => Status == ShipmentOutcome.Shipped.Name;
}

/// <summary>One page of a search, newest shipment first; <paramref name="Count"/> is the number of matches on all pages.</summary>
public sealed record ShipmentPage(int Count, int Page, int PageSize, IReadOnlyList<ShipmentView> Results);
