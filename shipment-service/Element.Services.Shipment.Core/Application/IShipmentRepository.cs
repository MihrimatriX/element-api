using Element.Services.Shipment.Core.Domain;

namespace Element.Services.Shipment.Core.Application;

/// <summary>Port: where the shipments are kept.</summary>
public interface IShipmentRepository
{
    /// <summary>
    /// What was decided about an order, or null when it has no shipment yet. Only the decision: a row that an older
    /// version wrote may hold an order that could not be opened today, and its decision still stands.
    /// </summary>
    Task<ShipmentOutcome?> FindOutcomeAsync(Guid orderId, CancellationToken ct);

    /// <summary>
    /// Stores a new shipment. Throws when the order already has one or the tracking number is taken: two
    /// requests can both find nothing, and only the store can tell which of them was first.
    /// </summary>
    Task AddAsync(OrderShipment shipment, CancellationToken ct);

    /// <summary>Deletes every shipment of an account and returns how many there were.</summary>
    Task<int> DeleteForCustomerAsync(Guid customerId, CancellationToken ct);
}
