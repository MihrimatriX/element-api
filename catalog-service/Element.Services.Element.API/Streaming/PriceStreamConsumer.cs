using Element.Services.Element.API.Controllers;
using Element.Services.Element.Infrastructure.Persistence;
using Element.Shared.Events;
using MassTransit;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Element.Services.Element.API.Streaming;

/// <summary>
/// Turns each price event into one frame for the live stream of this replica. It reads the event from the
/// broker, not from the code that changed the price, for two reasons: the event is sent only after the price
/// is committed, and every replica has a queue of its own, so each one streams every change whichever
/// replica made it. It keeps no state and never throws: a frame that cannot be built is skipped, because the
/// next tick carries every price again.
/// </summary>
public class PriceStreamConsumer : IConsumer<ElementPricesChangedEvent>
{
    /// <summary>Prefix of the per-replica queue this consumer reads; the rest of the name is unique per process.</summary>
    public const string QueueNamePrefix = "catalog-price-stream-";

    private const string OpenPricesCacheKey = "market:open-prices";

    // Shorter than the 15 s tick, so each tick reads the 24h opening prices once and the order and desk-sale
    // nudges that follow within seconds reuse them.
    private static readonly TimeSpan OpenPricesTtl = TimeSpan.FromSeconds(10);

    private readonly PriceStreamHub _hub;
    private readonly EfElementRepository _repository;
    private readonly IMemoryCache _cache;
    private readonly MarketOptions _market;
    private readonly ILogger<PriceStreamConsumer> _logger;

    public PriceStreamConsumer(
        PriceStreamHub hub,
        EfElementRepository repository,
        IMemoryCache cache,
        IOptions<MarketOptions> market,
        ILogger<PriceStreamConsumer> logger)
    {
        _hub = hub;
        _repository = repository;
        _cache = cache;
        _market = market.Value;
        _logger = logger;
    }

    /// <summary>A queue name no other process uses: the host name tells replicas apart in the broker's queue list.</summary>
    public static string NewQueueName() =>
        $"{QueueNamePrefix}{Environment.MachineName.ToLowerInvariant()}-{Guid.NewGuid().ToString("N")[..8]}";

    /// <summary>Publishes the event's prices as one frame; does nothing while nobody is connected.</summary>
    public async Task Consume(ConsumeContext<ElementPricesChangedEvent> context)
    {
        if (_hub.ConnectionCount == 0)
        {
            return;
        }

        try
        {
            var openPrices = await OpenPricesAsync(context.CancellationToken);
            var frame = PriceStreamFrame.From(context.Message, openPrices, _market.EffectiveSpreadPct);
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

    private async Task<IReadOnlyDictionary<string, decimal>> OpenPricesAsync(CancellationToken ct) =>
        (await _cache.GetOrCreateAsync(OpenPricesCacheKey, entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = OpenPricesTtl;
            return _repository.GetOldestPriceSinceAsync(DateTime.UtcNow.AddHours(-MarketController.ChangeWindowHours), ct);
        }))!;
}
