using Element.Shared.Events;

namespace Element.Services.Element.API.Streaming;

/// <summary>
/// Remembers when the newest price of each element that reached this replica was made. The outbox of every trade sends
/// for itself, so an event can arrive after a newer one; streamed in that order, open pages would show the old price
/// until the next tick. One per process, because it outlives the consumer, which exists for one message.
/// </summary>
public sealed class StreamedPrices
{
    private readonly Dictionary<string, DateTime> _newest = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();

    /// <summary>
    /// The event without the prices that are older than one taken before. Decided per element: a tick that a trade has
    /// overtaken still brings the other prices.
    /// </summary>
    public ElementPricesChangedEvent TakeNewer(ElementPricesChangedEvent message)
    {
        lock (_gate)
        {
            var newer = (message.Prices ?? [])
                .Where(item => !_newest.TryGetValue(item.Symbol ?? "", out var newest) || newest <= message.ChangedAt)
                .ToList();
            newer.ForEach(item => _newest[item.Symbol ?? ""] = message.ChangedAt);
            return message with { Prices = newer };
        }
    }
}
