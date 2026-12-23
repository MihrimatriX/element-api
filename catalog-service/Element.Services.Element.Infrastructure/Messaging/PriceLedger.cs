using Element.Services.Element.Core.Application.Ports;
using Element.Services.Element.Core.Domain;
using Element.Services.Element.Core.Entities;
using Element.Services.Element.Infrastructure.Persistence;
using Element.Shared.Events;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Element.Services.Element.Infrastructure.Messaging;

/// <summary>
/// Writes price changes to the PriceHistories table and announces them as one <see cref="ElementPricesChangedEvent"/>.
/// Publishing here only adds an outbox row to the same DbContext: it commits with the price, and MassTransit's
/// delivery service sends it afterwards. Nothing reaches RabbitMQ when the transaction rolls back.
/// </summary>
public sealed class PriceLedger(ElementDbContext context, IPublishEndpoint outbox) : IPriceLedger
{
    public async Task RecordAsync(IReadOnlyCollection<PriceChanged> changes, CancellationToken ct)
    {
        context.PriceHistories.AddRange(changes.Select(ElementPriceHistory.Of));
        await outbox.Publish(
            new ElementPricesChangedEvent(
                changes.Max(change => change.At),
                changes.Select(change => new ElementPriceItem(change.Symbol, change.Price)).ToList()),
            ct);
    }

    public Task<int> DeleteBeforeAsync(DateTime cutoff, CancellationToken ct) =>
        context.PriceHistories.Where(point => point.Timestamp < cutoff).ExecuteDeleteAsync(ct);
}
