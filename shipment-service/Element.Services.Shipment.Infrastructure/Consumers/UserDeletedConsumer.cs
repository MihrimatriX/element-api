using Element.Services.Shipment.Core.Application;
using Element.Shared.Events;
using MassTransit;
using Microsoft.Extensions.Logging;

namespace Element.Services.Shipment.Infrastructure.Consumers;

/// <summary>
/// Removes the shipments of a deleted account. identity-service announces a deletion twice (with the delete
/// and again after its follow-up delay), so the second run also removes a shipment that was opened for an
/// order still in flight. Deleting what is already gone does nothing, so any number of repeats is safe.
/// </summary>
public class UserDeletedConsumer(IShipmentRepository shipments, ILogger<UserDeletedConsumer> logger) : IConsumer<UserDeletedEvent>
{
    /// <summary>The queue the deletions are read from.</summary>
    public const string QueueName = "shipment-user-deleted";

    public async Task Consume(ConsumeContext<UserDeletedEvent> context)
    {
        var removed = await shipments.DeleteForCustomerAsync(context.Message.UserId, context.CancellationToken);
        if (removed > 0)
        {
            // The count only: the id is what was asked to be forgotten.
            logger.LogInformation("Removed {Count} shipments of a deleted account", removed);
        }
    }
}
