using Element.Services.Element.Core.Application.Ports;
using Element.Services.Element.Core.Domain;

namespace Element.Services.Element.Core.Application;

/// <summary>
/// Use case: one tick of the simulated market. Every element drifts a little around its anchor price; all moves are
/// one transaction with one timestamp and one message. A price that would reach the floor stays where it is.
/// </summary>
public sealed class TickMarket(IElementStore elements, IPriceLedger ledger, AnchorPrices anchors, Random random, TimeProvider clock)
{
    /// <summary>Moves every price once and returns how many moved.</summary>
    public Task<int> ExecuteAsync(CancellationToken ct = default) =>
        elements.InTransactionAsync(async token =>
        {
            // Locked while they are read: a trade settled at the same moment waits instead of being overwritten.
            var all = await elements.LockAllAsync(token);
            var now = clock.GetUtcNow().UtcDateTime;
            var changes = all
                .Select(element => element.Drift(anchors.Of(element.Symbol), noise: random.NextDouble() * 2 - 1, now))
                .OfType<PriceChanged>()
                .ToList();

            // One message per tick, not one per element: 118 of them every 15 s were about 680 000 outbox rows a day.
            if (changes.Count > 0)
            {
                await ledger.RecordAsync(changes, token);
            }

            return changes.Count;
        }, ct);
}
