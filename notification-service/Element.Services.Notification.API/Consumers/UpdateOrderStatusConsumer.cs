using Element.Services.Notification.API.Application;
using Element.Services.Notification.API.Contracts;
using Element.Services.Notification.API.Domain;
using Element.Shared.Events;
using MassTransit;

namespace Element.Services.Notification.API.Consumers;

/// <summary>
/// Turns every order status change from the order saga into an "order.updated" webhook
/// delivered only to the webhooks registered by the order's own customer.
/// </summary>
public class UpdateOrderStatusConsumer(CustomerFanout webhooks, TimeProvider clock, ILogger<UpdateOrderStatusConsumer> logger)
    : IConsumer<UpdateOrderStatusEvent>
{
    /// <summary>The queue the status changes are read from.</summary>
    public const string QueueName = "notification-order-updates";

    /// <summary>
    /// Status changes in progress at the same time. A hook that does not answer keeps its event busy for up to 18
    /// seconds, and they only wait on the network, so more than the default (16 on a small server) cost next to nothing.
    /// How many of them one customer's dead endpoint may keep is limited by <see cref="CustomerFanout"/>.
    /// </summary>
    public const int ConcurrentEvents = 64;

    /// <summary>Sends the new order status to the customer's "order.updated" webhooks; skips events without a customer.</summary>
    public async Task Consume(ConsumeContext<UpdateOrderStatusEvent> context)
    {
        var update = context.Message;
        logger.LogInformation("Received order status update for Order {OrderId}: {Status}", update.OrderId, update.Status);

        // Order details are private: without a known owner there is nobody we may send them to.
        // The web app polls its authenticated order endpoint instead.
        if (update.CustomerId is not { } customerId || customerId == Guid.Empty)
        {
            return;
        }

        // Delivery is at-least-once (a redelivery after a crash posts again); the broker message id stays the same,
        // so receivers can drop repeats by the X-Element-Delivery header.
        var message = new WebhookMessage(OrderUpdatedPayload.EventName, OrderUpdatedPayload.From(update, clock.GetUtcNow()), context.MessageId);
        await webhooks.PublishAsync(message, customerId, context.CancellationToken);
    }
}
