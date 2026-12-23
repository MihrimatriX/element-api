namespace Element.Services.Shipment.Infrastructure.Entities;

/// <summary>
/// One row of the "Shipments" table. It has no rules: those live in the OrderShipment aggregate, and the table
/// repeats them as constraints (see the migrations). Rows are written once and never changed.
/// </summary>
public sealed class ShipmentRecord
{
    public required Guid Id { get; init; }

    /// <summary>Unique: an order has at most one shipment.</summary>
    public required Guid OrderId { get; init; }

    /// <summary>The account id as text. New rows have it in lower case; compare without regard to case for the old ones.</summary>
    public required string CustomerId { get; init; }

    public required string ElementSymbol { get; init; }

    /// <summary>Ordered amount in grams.</summary>
    public required decimal Quantity { get; init; }

    /// <summary>"Shipped" or "Failed".</summary>
    public required string Status { get; init; }

    /// <summary>Unique; null for a failed shipment.</summary>
    public required string? TrackingNumber { get; init; }

    public required DateTime CreatedAt { get; init; }

    /// <summary>Null for a failed shipment.</summary>
    public required DateTime? DispatchedAt { get; init; }
}
