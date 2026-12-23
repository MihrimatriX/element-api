using Element.Services.Element.Core.Application.Ports;
using Element.Services.Element.Core.Domain;
using Element.Shared.Events;
using MassTransit;

namespace Element.Services.Element.API.Streaming;

/// <summary>
/// Turns each price event into one frame for the live stream of this replica. It reads the event from the
/// broker, not from the code that changed the price, for two reasons: the event is sent only after the price
/// is committed, and every replica has a queue of its own, so each one streams every change whichever
/// replica made it. An event that a newer one has overtaken is not streamed (<see cref="StreamedPrices"/>). It never
/// throws: a frame that cannot be built is skipped, because the next tick carries every price again.
/// </summary>
public class PriceStreamConsumer : IConsumer<ElementPricesChangedEvent>
{
    /// <summary>Prefix of the per-replica queue this consumer reads; the rest of the name is unique per process.</summary>
    public const string QueueNamePrefix = "catalog-price-stream-";

    private readonly PriceStreamHub _hub;
    private readonly StreamedPrices _streamed;
    private readonly ICatalogueSnapshot _snapshot;
    private readonly Spread _spread;
    private readonly ILogger<PriceStreamConsumer> _logger;

    public PriceStreamConsumer(
        PriceStreamHub hub, StreamedPrices streamed, ICatalogueSnapshot snapshot, Spread spread, ILogger<PriceStreamConsumer> logger)
    {
        _hub = hub;
        _streamed = streamed;
        _snapshot = snapshot;
        _spread = spread;
        _logger = logger;
    }

    /// <summary>A queue name no other process uses: the host name tells replicas apart in the broker's queue list.</summary>
    public static string NewQueueName() =>
        $"{QueueNamePrefix}{Environment.MachineName.ToLowerInvariant()}-{Guid.NewGuid().ToString("N")[..8]}";

    /// <summary>Publishes the event's prices as one frame; does nothing while nobody is connected.</summary>
    public async Task Consume(ConsumeContext<ElementPricesChangedEvent> context)
    {
        // Before the look at the hub: a visitor who comes next has read the newer price from the board already.
        var message = _streamed.TakeNewer(context.Message);
        if (_hub.ConnectionCount == 0)
        {
            return;
        }

        try
        {
            var openPrices = await _snapshot.OpenPricesAsync(context.CancellationToken);
            var frame = PriceStreamFrame.From(message, openPrices, _spread);
            if (frame.Prices.Count > 0)
            {
                _hub.Publish(frame.ToJson());
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Not rethrown: a retry would stream an old price after newer ones, and the queue is deleted with
            // the process, so a parked message would have nowhere to go.
            _logger.LogWarning(ex, "Price frame skipped; the next tick carries every price again.");
        }
    }
}
