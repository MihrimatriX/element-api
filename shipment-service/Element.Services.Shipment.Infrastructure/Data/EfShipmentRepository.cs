using Element.Services.Shipment.Core.Application;
using Element.Services.Shipment.Core.Domain;
using Element.Services.Shipment.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;

namespace Element.Services.Shipment.Infrastructure.Data;

/// <summary>Keeps the shipments in PostgreSQL and translates the aggregate into its row.</summary>
public sealed class EfShipmentRepository(ShipmentDbContext context) : IShipmentRepository
{
    public async Task<ShipmentOutcome?> FindOutcomeAsync(Guid orderId, CancellationToken ct)
    {
        var row = await context.Shipments.AsNoTracking().FirstOrDefaultAsync(shipment => shipment.OrderId == orderId, ct);
        return row switch
        {
            null => null,
            // The constraints do not cover rows from before them, so the number and the time may be missing.
            { Status: ShipmentOutcome.Shipped.Name } => new ShipmentOutcome.Shipped(TrackingNumber.Issued(row.TrackingNumber ?? ""), row.DispatchedAt ?? row.CreatedAt),
            _ => ShipmentOutcome.Failed.Earlier,
        };
    }

    public async Task AddAsync(OrderShipment shipment, CancellationToken ct)
    {
        context.Shipments.Add(ToRow(shipment));
        await context.SaveChangesAsync(ct);
    }

    /// <summary>One DELETE statement, so an erasure that runs at the same time cannot make this one fail.</summary>
    public Task<int> DeleteForCustomerAsync(Guid customerId, CancellationToken ct)
    {
        var owner = customerId.ToString();
        return context.Shipments.Where(shipment => shipment.CustomerId.ToLower() == owner).ExecuteDeleteAsync(ct);
    }

    private static ShipmentRecord ToRow(OrderShipment shipment)
    {
        var (trackingNumber, dispatchedAt) = shipment.Outcome.Match<(string?, DateTime?)>(
            shipped => (shipped.TrackingNumber.Value, shipped.DispatchedAt),
            _ => (null, null));
        return new ShipmentRecord
        {
            Id = shipment.Id,
            OrderId = shipment.Order.Id,
            CustomerId = shipment.Order.CustomerId.ToString(),
            ElementSymbol = shipment.Order.ElementSymbol,
            Quantity = shipment.Order.Grams,
            Status = shipment.Outcome.Status,
            TrackingNumber = trackingNumber,
            CreatedAt = shipment.OpenedAt,
            DispatchedAt = dispatchedAt,
        };
    }
}
