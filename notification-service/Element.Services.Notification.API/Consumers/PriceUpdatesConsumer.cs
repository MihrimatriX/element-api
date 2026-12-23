using Element.Services.Notification.API.Application;
using Element.Services.Notification.API.Contracts;
using Element.Services.Notification.API.Domain;
using Element.Shared.Events;
using MassTransit;

namespace Element.Services.Notification.API.Consumers;

/// <summary>
/// Turns the catalogue's price events into "price.updated" webhooks for every subscriber. The events are
/// taken in batches and merged, so a simulator tick and the sales around it are one delivery, and a backlog
/// (a slow round of deliveries, a restart) becomes one delivery with the latest prices instead of a queue of
/// old ones. Nothing here is retried: the next price event replaces this one within seconds.
/// </summary>
public class PriceUpdatesConsumer(BroadcastFanout webhooks, TimeProvider clock, ILogger<PriceUpdatesConsumer> logger)
    : IConsumer<Batch<ElementPricesChangedEvent>>
{
    /// <summary>The queue the price events are read from.</summary>
    public const string QueueName = "notification-price-updates";

    /// <summary>Price events merged into one delivery at most.</summary>
    public const int BatchMessageLimit = 100;

    /// <summary>How long a batch waits for more events after its first one.</summary>
    public static readonly TimeSpan BatchTimeLimit = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How long the broker keeps a price event nobody took (the queue's message TTL). While this service is
    /// stopped the catalogue keeps publishing; without a limit the queue would grow by every tick of the outage.
    /// </summary>
    public static readonly TimeSpan QueuedEventLifetime = TimeSpan.FromSeconds(60);

    /// <summary>Delivers the latest price of every element named in the batch; a batch of old prices is dropped.</summary>
    public async Task Consume(ConsumeContext<Batch<ElementPricesChangedEvent>> context)
    {
        var batch = context.Message;
        var payload = PriceUpdatedPayload.From(batch.Select(item => item.Message), clock.GetUtcNow());
        if (payload is null)
        {
            logger.LogInformation("Dropped {Count} price events that are too old to announce", batch.Length);
            return;
        }

        // The id of the newest event names the delivery: a batch the broker hands over again after a crash
        // ends with the same event, so receivers can drop the repeat by the X-Element-Delivery header.
        var newest = batch.MaxBy(item => item.Message.ChangedAt);

        try
        {
            var message = new WebhookMessage(PriceUpdatedPayload.EventName, payload, newest?.MessageId);
            var result = await webhooks.PublishAsync(message, context.CancellationToken);
            if (result.Failed > 0 || result.Slow > 0 || !result.Complete)
            {
                logger.LogInformation(
                    "price.updated reached {Hooks} hooks: {Failed} failed, {Slow} slow, {Paused} paused, all pages read: {Complete}",
                    result.Hooks, result.Failed, result.Slow, result.Paused, result.Complete);
            }
        }
        catch (Exception ex) when (!context.CancellationToken.IsCancellationRequested)
        {
            // Throwing would make the broker retry for two minutes and then park prices nobody wants any more.
            logger.LogWarning(ex, "price.updated could not be delivered; the next price event replaces it");
        }
    }
}
