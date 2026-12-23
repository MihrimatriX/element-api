using Element.Services.Shipment.Core.Application;
using Element.Shared.Events;
using MassTransit;
using Microsoft.Extensions.Logging;

namespace Element.Services.Shipment.Infrastructure.Consumers;

/// <summary>
/// Hands the order saga's request to <see cref="ShipmentService.ShipAsync"/> and answers with the outcome. Runs
/// inside MassTransit's EF Core inbox/outbox: the shipment row, the inbox row and the reply commit together, and
/// a second copy of the same request that lost the race for the unique index is retried and reads the decision back.
/// A request that is not a paid order (no owner, no grams) throws an <see cref="ArgumentException"/>; no retry can
/// change that, so the message is parked in the _error queue at once.
/// </summary>
public class ShipmentRequestedConsumer(ShipmentService shipments, ILogger<ShipmentRequestedConsumer> logger)
    : IConsumer<ShipmentRequestedEvent>
{
    /// <summary>The queue the requests are read from.</summary>
    public const string QueueName = "shipment-requested-queue";

    public async Task Consume(ConsumeContext<ShipmentRequestedEvent> context)
    {
        var (orderId, customerId, elementSymbol, grams) = context.Message;
        var outcome = await shipments.ShipAsync(new ShipmentRequest(orderId, customerId, elementSymbol, grams), context.CancellationToken);

        await outcome.Match(
            shipped =>
            {
                logger.LogInformation("Shipment for Order {OrderId} dispatched. Tracking: {TrackingNumber}", orderId, shipped.TrackingNumber.Value);
                return context.Publish(new ShipmentDispatchedEvent(orderId, shipped.TrackingNumber.Value));
            },
            failed =>
            {
                logger.LogWarning("Shipment failed for Order {OrderId}: {Reason}", orderId, failed.Reason);
                return context.Publish(new ShipmentFailedEvent(orderId, failed.Reason));
            });
    }
}
