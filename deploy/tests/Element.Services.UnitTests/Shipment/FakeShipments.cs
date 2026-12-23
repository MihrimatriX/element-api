using Element.Services.Shipment.Core.Application;
using Element.Services.Shipment.Core.Domain;

namespace Element.Services.UnitTests.Shipment;

/// <summary>The shipment store in memory. Like the real one it refuses a second shipment for an order.</summary>
internal sealed class FakeShipments : IShipmentRepository
{
    public List<OrderShipment> Stored { get; } = [];

    /// <summary>Decisions an earlier version made, by order.</summary>
    public Dictionary<Guid, ShipmentOutcome> Earlier { get; } = [];

    public Task<ShipmentOutcome?> FindOutcomeAsync(Guid orderId, CancellationToken ct) =>
        Task.FromResult(Stored.SingleOrDefault(shipment => shipment.Order.Id == orderId)?.Outcome ?? Earlier.GetValueOrDefault(orderId));

    public Task AddAsync(OrderShipment shipment, CancellationToken ct)
    {
        if (Stored.Any(other => other.Order.Id == shipment.Order.Id))
        {
            throw new InvalidOperationException("The order already has a shipment.");
        }

        Stored.Add(shipment);
        return Task.CompletedTask;
    }

    public Task<int> DeleteForCustomerAsync(Guid customerId, CancellationToken ct) =>
        Task.FromResult(Stored.RemoveAll(shipment => shipment.Order.CustomerId == customerId));
}
