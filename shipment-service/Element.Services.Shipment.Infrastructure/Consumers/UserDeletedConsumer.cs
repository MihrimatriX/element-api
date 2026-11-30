using Element.Services.Shipment.Infrastructure.Data;
using Element.Shared.Events;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Element.Services.Shipment.Infrastructure.Consumers;

/// <summary>
/// Removes the shipments of a deleted account. identity-service announces a deletion twice (with the delete
/// and again after its follow-up delay), so the second run also removes a shipment that was opened for an
/// order still in flight. Deleting what is already gone does nothing, so any number of repeats is safe.
/// </summary>
public class UserDeletedConsumer : IConsumer<UserDeletedEvent>
{
    /// <summary>The queue the deletions are read from.</summary>
    public const string QueueName = "shipment-user-deleted";

    private readonly ShipmentDbContext _context;
    private readonly ILogger<UserDeletedConsumer> _logger;

    /// <summary>Creates the consumer on the shipment database.</summary>
    public UserDeletedConsumer(ShipmentDbContext context, ILogger<UserDeletedConsumer> logger)
    {
        _context = context;
        _logger = logger;
    }

    /// <summary>Deletes every shipment whose customer is the deleted account.</summary>
    public async Task Consume(ConsumeContext<UserDeletedEvent> context)
    {
        // The order saga sends the customer id as text; compare without regard to letter case.
        var customerId = context.Message.UserId.ToString().ToLowerInvariant();
        var shipments = await _context.Shipments
            .Where(shipment => shipment.CustomerId.ToLower() == customerId)
            .ToListAsync(context.CancellationToken);
        if (shipments.Count == 0)
        {
            return;
        }

        _context.Shipments.RemoveRange(shipments);
        await _context.SaveChangesAsync(context.CancellationToken);
        _logger.LogInformation("Removed {Count} shipments of a deleted account", shipments.Count);
    }
}
