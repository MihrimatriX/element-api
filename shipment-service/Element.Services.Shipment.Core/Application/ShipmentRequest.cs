using Element.Services.Shipment.Core.Domain;

namespace Element.Services.Shipment.Core.Application;

/// <summary>
/// What the order saga asks for, as it arrived. It is checked only when a shipment has to be opened for it: an order
/// that has its shipment already gets its answer, whatever an older version accepted at the time.
/// </summary>
public sealed record ShipmentRequest(Guid OrderId, string CustomerId, string ElementSymbol, decimal Grams)
{
    /// <summary>The order in it; throws an <see cref="ArgumentException"/> when this can never be one.</summary>
    public PaidOrder ToPaidOrder() =>
        new(OrderId, Guid.TryParse(CustomerId, out var customerId) ? customerId : Guid.Empty, ElementSymbol, Grams);
}
