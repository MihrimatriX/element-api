using Element.Services.Shipment.Core.Domain;

namespace Element.Services.Shipment.Core.Application;

/// <summary>
/// Ships orders. It runs inside the transaction of the message that asked for it (see the receive endpoints in
/// Program.cs), so the shipment it stores and the answer to the saga commit together.
/// </summary>
public sealed class ShipmentService(IShipmentRepository shipments, CarrierLimit carrierLimit, TimeProvider clock)
{
    /// <summary>
    /// Ships an order once. The first request opens the shipment; every later one, whether the broker or the
    /// order saga repeats it, gets the decision that was made then.
    /// </summary>
    public async Task<ShipmentOutcome> ShipAsync(ShipmentRequest request, CancellationToken ct)
    {
        if (await shipments.FindOutcomeAsync(request.OrderId, ct) is { } decided)
        {
            return decided;
        }

        var opened = OrderShipment.Open(request.ToPaidOrder(), carrierLimit, clock.GetUtcNow().UtcDateTime);
        await shipments.AddAsync(opened, ct);
        return opened.Outcome;
    }
}
