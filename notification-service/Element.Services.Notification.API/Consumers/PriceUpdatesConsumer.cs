using Element.Services.Notification.API.Webhooks;
using Element.Shared.Events;
using MassTransit;

namespace Element.Services.Notification.API.Consumers;

/// <summary>
/// Turns the catalogue's price events into "price.updated" webhooks for every subscriber. The events are
/// taken in batches and merged, so a simulator tick and the sales around it are one delivery, and a backlog
/// (a slow round of deliveries, a restart) becomes one delivery with the latest prices instead of a queue of
/// old ones. Nothing here is retried: the next price event replaces this one within seconds.
/// </summary>
public class PriceUpdatesConsumer : IConsumer<Batch<ElementPricesChangedEvent>>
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

    private readonly WebhookFanout _webhooks;
    private readonly TimeProvider _clock;
    private readonly ILogger<PriceUpdatesConsumer> _logger;

    /// <summary>Creates the consumer with the webhook sender, the clock and a logger.</summary>
    public PriceUpdatesConsumer(WebhookFanout webhooks, TimeProvider clock, ILogger<PriceUpdatesConsumer> logger)
    {
        _webhooks = webhooks;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Delivers the latest price of every element named in the batch; a batch of old prices is dropped.</summary>
    public async Task Consume(ConsumeContext<Batch<ElementPricesChangedEvent>> context)
    {
        var batch = context.Message;
        var payload = PriceUpdatedPayload.From(batch.Select(item => item.Message), _clock.GetUtcNow());
        if (payload is null)
        {
            _logger.LogInformation("Dropped {Count} price events that are too old to announce", batch.Length);
            return;
        }

        // The id of the newest event names the delivery: a batch the broker hands over again after a crash
        // ends with the same event, so receivers can drop the repeat by the X-Element-Delivery header.
        var newest = batch.MaxBy(item => item.Message.ChangedAt);

        try
        {
            var result = await _webhooks.BroadcastAsync(
                PriceUpdatedPayload.EventName, payload, context.CancellationToken, newest?.MessageId);
            if (result.Failed > 0 || !result.Complete)
            {
                _logger.LogInformation(
                    "price.updated reached {Hooks} hooks: {Failed} failed, {Paused} paused, all pages read: {Complete}",
                    result.Hooks, result.Failed, result.Paused, result.Complete);
            }
        }
        catch (Exception ex) when (!context.CancellationToken.IsCancellationRequested)
        {
            // Throwing would make the broker retry for two minutes and then park prices nobody wants any more.
            _logger.LogWarning(ex, "price.updated could not be delivered; the next price event replaces it");
        }
    }
}
