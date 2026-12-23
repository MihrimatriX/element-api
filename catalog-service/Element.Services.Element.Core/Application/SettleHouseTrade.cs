using Element.Services.Element.Core.Application.Ports;
using Element.Services.Element.Core.Domain;
using Element.Services.Element.Core.Entities;

namespace Element.Services.Element.Core.Application;

/// <summary>What settling a trade did to the market.</summary>
public enum Settlement
{
    /// <summary>The price moved, and history, marker and message are written.</summary>
    PriceMoved,

    /// <summary>This trade had already moved the price; nothing changed.</summary>
    AlreadySettled,

    /// <summary>The catalogue has no such element; nothing changed.</summary>
    UnknownElement
}

/// <summary>
/// Use case: a trade with the house moves the price of its element, once. Price, history point, marker and message
/// are one transaction.
/// </summary>
public sealed class SettleHouseTrade(IElementStore elements, ITradeBook trades, IPriceLedger ledger, TimeProvider clock)
{
    public Task<Settlement> ExecuteAsync(HouseTrade trade, CancellationToken ct = default) =>
        elements.InTransactionAsync(async token =>
        {
            // The element first: a second delivery of the same trade waits here and then finds the first one's marker.
            var element = await elements.LockAsync(trade.Symbol, token);
            if (element is null)
            {
                return Settlement.UnknownElement;
            }

            var marker = await trades.FindAsync(trade.Id, token);
            if (marker is { IsPriced: true })
            {
                return Settlement.AlreadySettled;
            }

            var now = clock.GetUtcNow().UtcDateTime;
            var change = element.RecordTrade(trade, now);
            if (marker is null)
            {
                trades.Add(TradeMarker.For(trade, element, now));
            }
            else
            {
                marker.MarkPriced();
            }

            await ledger.RecordAsync([change], token);
            return Settlement.PriceMoved;
        }, ct);
}
