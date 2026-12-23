using Element.Services.Element.Core.Application;
using Element.Services.Element.Infrastructure.Inventory;
using Element.Shared.Events;
using MassTransit;
using Microsoft.Extensions.Logging;

namespace Element.Services.Element.Infrastructure.Messaging.Consumers;

/// <summary>
/// Copies the stock levels inventory-service announces after each change, so the stock the catalogue shows is the
/// stock an order is checked against. Runs inside MassTransit's EF Core inbox/outbox like
/// <see cref="OrderCompletedConsumer"/>; the version rule makes a late, repeated or out-of-order level harmless.
/// </summary>
public sealed class StockLevelsChangedConsumer(CopyStockLevels copy, ILogger<StockLevelsChangedConsumer> logger) : IConsumer<StockLevelsChangedEvent>
{
    public async Task Consume(ConsumeContext<StockLevelsChangedEvent> context)
    {
        var levels = StockLevelTranslator.Translate(context.Message.Items);
        var changed = await copy.ExecuteAsync(levels, context.CancellationToken);

        // Debug: one line per order step would flood the container log.
        logger.LogDebug("Stock copy: {Changed} elements changed by {Announced} announced levels.", changed, levels.Count);
    }
}
