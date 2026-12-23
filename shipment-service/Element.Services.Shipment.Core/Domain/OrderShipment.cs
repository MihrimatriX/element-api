namespace Element.Services.Shipment.Core.Domain;

/// <summary>
/// The shipment of one order: the aggregate of this service. The carrier decides once, when it is opened, and
/// nothing about it changes afterwards. That is what makes a repeated request safe: it reads the decision back.
/// Nothing is ever done to a stored shipment, so there is no way to load one.
/// </summary>
public sealed class OrderShipment
{
    private OrderShipment(Guid id, PaidOrder order, DateTime openedAt, ShipmentOutcome outcome)
    {
        Id = id;
        Order = order;
        OpenedAt = openedAt;
        Outcome = outcome;
    }

    public Guid Id { get; }

    public PaidOrder Order { get; }

    public DateTime OpenedAt { get; }

    public ShipmentOutcome Outcome { get; }

    /// <summary>Opens the shipment of <paramref name="order"/>: refused by the carrier limit, or dispatched at once under a new tracking number.</summary>
    public static OrderShipment Open(PaidOrder order, CarrierLimit limit, DateTime now)
    {
        ShipmentOutcome outcome = limit.Refuses(order)
            ? new ShipmentOutcome.Failed(FormattableString.Invariant(
                $"Shipment rejected: quantity {order.Grams}g exceeds carrier limit ({limit.Grams}g)."))
            : new ShipmentOutcome.Shipped(TrackingNumber.Generate(), now);
        return new OrderShipment(Guid.NewGuid(), order, now, outcome);
    }
}
