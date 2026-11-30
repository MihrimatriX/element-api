using MassTransit.EntityFrameworkCoreIntegration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Element.Services.IntegrationTests.Infrastructure;

/// <summary>
/// Checks that a service's MassTransit inbox row has a concurrency token PostgreSQL really changes. The inbox
/// records a message in one transaction and reads the row again in the next one, but Entity Framework hands
/// back the copy it already tracks. Without a working token a redelivery that got in between went unnoticed:
/// both deliveries ran the consumer and each reply was sent twice.
/// </summary>
public static class InboxConcurrencyAssert
{
    /// <summary>
    /// Plays that interleaving with two contexts from <paramref name="services"/> and expects the first
    /// delivery's write to fail, which makes MassTransit retry it and find the message already handled.
    /// </summary>
    public static async Task RejectsTheStaleCopyAsync<TContext>(IServiceProvider services)
        where TContext : DbContext
    {
        await using var firstScope = services.CreateAsyncScope();
        await using var secondScope = services.CreateAsyncScope();
        var firstDelivery = firstScope.ServiceProvider.GetRequiredService<TContext>();
        var redelivery = secondScope.ServiceProvider.GetRequiredService<TContext>();

        // The first delivery records the message and keeps tracking the row.
        var row = new InboxState
        {
            MessageId = Guid.NewGuid(),
            ConsumerId = Guid.NewGuid(),
            LockId = Guid.NewGuid(),
            Received = DateTime.UtcNow,
        };
        firstDelivery.Add(row);
        await firstDelivery.SaveChangesAsync();

        // A redelivery of the same message handles it in between.
        var sameRow = await redelivery.Set<InboxState>().SingleAsync(state => state.MessageId == row.MessageId);
        sameRow.Consumed = DateTime.UtcNow;
        await redelivery.SaveChangesAsync();

        // The first delivery still sees "not consumed" and writes on.
        row.ReceiveCount++;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => firstDelivery.SaveChangesAsync());
    }
}
