using Element.Services.Element.Core.Domain;
using Element.Services.Element.Infrastructure.Persistence;
using Element.Shared.Events;
using MassTransit;
using Microsoft.Extensions.Logging;

namespace Element.Services.Element.Infrastructure.Messaging.Consumers;

/// <summary>
/// Copies the stock levels inventory-service announces after each change into the element rows, so the stock
/// the catalogue shows is the stock an order is checked against. Runs inside MassTransit's EF Core inbox/outbox
/// like <see cref="OrderCompletedConsumer"/>; the version rule in <see cref="StockCopy"/> also makes a late,
/// repeated or out-of-order level harmless.
/// </summary>
public class StockLevelsChangedConsumer : IConsumer<StockLevelsChangedEvent>
{
    private readonly ElementDbContext _context;
    private readonly ILogger<StockLevelsChangedConsumer> _logger;

    public StockLevelsChangedConsumer(ElementDbContext context, ILogger<StockLevelsChangedConsumer> logger)
    {
        _context = context;
        _logger = logger;
    }

    /// <summary>Locks the named elements (in Id order, like the price tick) and takes every level that is not older than the copy.</summary>
    public async Task Consume(ConsumeContext<StockLevelsChangedEvent> context)
    {
        var levels = (context.Message.Items ?? [])
            .Where(item => !string.IsNullOrWhiteSpace(item.Symbol))
            .Select(item => new StockLevel(item.Symbol, item.StockGrams, item.ReservedGrams, item.Version))
            .ToList();
        if (levels.Count == 0)
        {
            return;
        }

        var elements = await _context.LockElementsAsync(levels.Select(level => level.Symbol), context.CancellationToken);
        var changed = StockCopy.Apply(elements, levels);
        await _context.SaveChangesAsync(context.CancellationToken);

        // Debug: one line per order step would flood the container log.
        _logger.LogDebug("Stock copy: {Changed} of {Announced} announced levels applied.", changed, levels.Count);
    }
}
