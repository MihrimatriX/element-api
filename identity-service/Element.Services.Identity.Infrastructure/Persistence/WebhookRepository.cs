using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace Element.Services.Identity.Infrastructure.Persistence;

/// <summary>Webhook subscriptions in the <c>WebhookSubscriptions</c> table.</summary>
public sealed class WebhookRepository(IdentityAppDbContext database) : IWebhookRepository
{
    /// <inheritdoc />
    public Task<int> CountActiveAsync(Guid userId) =>
        database.WebhookSubscriptions.CountAsync(subscription => subscription.UserId == userId && subscription.IsActive);

    /// <inheritdoc />
    public void Add(WebhookSubscription subscription) => database.WebhookSubscriptions.Add(subscription);

    /// <inheritdoc />
    public async Task<IReadOnlyList<WebhookSubscription>> ListAsync(Guid userId) =>
        await database.WebhookSubscriptions
            .AsNoTracking()
            .Where(subscription => subscription.UserId == userId)
            .OrderByDescending(subscription => subscription.CreatedAt)
            .ToListAsync();

    /// <inheritdoc />
    public async Task<bool> RemoveAsync(Guid userId, Guid subscriptionId) =>
        await database.WebhookSubscriptions
            .Where(subscription => subscription.Id == subscriptionId && subscription.UserId == userId)
            .ExecuteDeleteAsync() > 0;

    /// <inheritdoc />
    public Task RemoveAllAsync(Guid userId) =>
        database.WebhookSubscriptions.Where(subscription => subscription.UserId == userId).ExecuteDeleteAsync();

    /// <inheritdoc />
    public async Task<IReadOnlyList<WebhookSubscription>> PageAsync(string? eventName, Guid? customerId, Guid? after, int limit)
    {
        var subscriptions = database.WebhookSubscriptions.AsNoTracking().Where(subscription => subscription.IsActive);
        if (eventName is not null)
        {
            // Neither of the two event names is part of the other, so looking for one inside the list is exact.
            subscriptions = subscriptions.Where(subscription => subscription.Events.ToLower().Contains(eventName));
        }

        if (customerId is { } customer)
        {
            subscriptions = subscriptions.Where(subscription => subscription.UserId == customer);
        }

        // Keyset paging on the primary key: a page costs the same wherever it starts, and a subscription
        // added or removed while the caller walks the pages cannot put a row into two pages.
        if (after is { } lastSeen)
        {
            subscriptions = subscriptions.Where(subscription => subscription.Id.CompareTo(lastSeen) > 0);
        }

        return await subscriptions.OrderBy(subscription => subscription.Id).Take(limit).ToListAsync();
    }
}
