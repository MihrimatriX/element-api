using Element.Shared.Events;

namespace Element.Services.Notification.API.Contracts;

/// <summary>
/// The signed body of one "price.updated" webhook: the latest price of every element whose price changed
/// since the delivery before it. Property names are sent as written here, like the "order.updated" body.
/// </summary>
/// <param name="ChangedAt">When the newest of these prices was set (UTC).</param>
/// <param name="Prices">One entry per element, ordered by symbol.</param>
/// <param name="Timestamp">When the body was built, in unix seconds: receivers reject stale or replayed deliveries.</param>
public sealed record PriceUpdatedPayload(DateTime ChangedAt, IReadOnlyList<PriceUpdatedItem> Prices, long Timestamp)
{
    /// <summary>The name of the webhook event.</summary>
    public const string EventName = "price.updated";

    /// <summary>
    /// Price events older than this are not announced any more. After the service was down the queue holds
    /// every price it missed; the current one follows within a simulator tick (15 s).
    /// </summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Merges the price events that arrived together into one body: per element the price of the newest
    /// event that names it. Null when there is nothing to announce: no price, or the newest event is older
    /// than <see cref="StaleAfter"/>.
    /// </summary>
    public static PriceUpdatedPayload? From(IEnumerable<ElementPricesChangedEvent> events, DateTimeOffset now)
    {
        var latest = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        DateTime? newest = null;

        // Oldest first, so a later event overwrites the price of an earlier one whatever order they arrived in.
        foreach (var priceEvent in events.OrderBy(priceEvent => priceEvent.ChangedAt))
        {
            newest = priceEvent.ChangedAt;
            foreach (var price in priceEvent.Prices ?? [])
            {
                latest[price.Symbol] = price.Price;
            }
        }

        if (newest is not { } changedAt || latest.Count == 0)
        {
            return null;
        }

        var changedAtUtc = changedAt.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(changedAt, DateTimeKind.Utc)
            : changedAt.ToUniversalTime();
        if (now - changedAtUtc > StaleAfter)
        {
            return null;
        }

        var prices = latest
            .OrderBy(price => price.Key, StringComparer.Ordinal)
            .Select(price => new PriceUpdatedItem(price.Key, price.Value))
            .ToList();
        return new PriceUpdatedPayload(changedAtUtc, prices, now.ToUnixTimeSeconds());
    }
}

/// <summary>One element's price per gram in a "price.updated" body.</summary>
public sealed record PriceUpdatedItem(string Symbol, decimal Price);
