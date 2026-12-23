using Element.Services.Element.Core.Application;
using Element.Services.Element.Core.Domain;
using Element.Shared.Events;
using MassTransit;
using Microsoft.Extensions.Logging;

namespace Element.Services.Element.Infrastructure.Messaging.Consumers;

/// <summary>
/// Grams a customer sold back to the house move the price of the element down. The grams go back on the shelf in
/// inventory-service. Runs inside MassTransit's EF Core inbox/outbox, like <see cref="OrderCompletedConsumer"/>.
/// </summary>
public sealed class ElementSoldConsumer(SettleHouseTrade settle, ILogger<ElementSoldConsumer> logger) : IConsumer<ElementSoldEvent>
{
    public async Task Consume(ConsumeContext<ElementSoldEvent> context)
    {
        var sale = context.Message;
        if (sale.Grams <= 0)
        {
            return;
        }

        // The sale event has no id of its own, so the message id is the idempotency key. The inbox already drops
        // redeliveries for a while; the marker keeps the rule after the inbox is pruned.
        if (context.MessageId is not { } saleId)
        {
            logger.LogWarning("Sale of {Grams} g {Symbol} ignored: without a message id a redelivery could not be told apart.",
                sale.Grams, sale.ElementSymbol);
            return;
        }

        var outcome = ElementSymbol.TryParse(sale.ElementSymbol, out var symbol)
            ? await settle.ExecuteAsync(HouseTrade.ForDeskSale(saleId, symbol, sale.Grams), context.CancellationToken)
            : Settlement.UnknownElement;

        if (outcome == Settlement.UnknownElement)
        {
            logger.LogWarning("Sale {SaleId} names {Symbol}, which is not in the catalogue; no price moved.", saleId, sale.ElementSymbol);
            return;
        }

        logger.LogInformation("Sale of {Grams} g {Symbol} settled on the market: {Outcome}.", sale.Grams, sale.ElementSymbol, outcome);
    }
}
