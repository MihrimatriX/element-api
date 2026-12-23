using Element.Services.Element.Core.Application;
using Element.Services.Element.Core.Domain;
using Element.Shared.Events;
using MassTransit;
using Microsoft.Extensions.Logging;

namespace Element.Services.Element.Infrastructure.Messaging.Consumers;

/// <summary>
/// A completed order moves the price of its element up. The stock itself is inventory-service's business.
/// Runs inside MassTransit's EF Core inbox/outbox: one transaction holds the inbox row and everything
/// <see cref="SettleHouseTrade"/> writes, and MassTransit commits it after this method returns.
/// </summary>
public sealed class OrderCompletedConsumer(SettleHouseTrade settle, ILogger<OrderCompletedConsumer> logger) : IConsumer<OrderCompletedEvent>
{
    public async Task Consume(ConsumeContext<OrderCompletedEvent> context)
    {
        var order = context.Message;
        if (order.Quantity <= 0)
        {
            return;
        }

        var outcome = ElementSymbol.TryParse(order.ElementSymbol, out var symbol)
            ? await settle.ExecuteAsync(HouseTrade.ForCompletedOrder(order.OrderId, symbol, order.Quantity), context.CancellationToken)
            : Settlement.UnknownElement;

        if (outcome == Settlement.UnknownElement)
        {
            logger.LogWarning("Order {OrderId} names {Symbol}, which is not in the catalogue; no price moved.", order.OrderId, order.ElementSymbol);
            return;
        }

        logger.LogInformation("Order {OrderId} settled on the market: {Outcome}.", order.OrderId, outcome);
    }
}
