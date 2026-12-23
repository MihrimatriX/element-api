using Element.Services.Identity.Core.Entities;

namespace Element.Services.Identity.Core.Application.Ports;

/// <summary>Stored webhook subscriptions.</summary>
public interface IWebhookRepository
{
    Task<int> CountActiveAsync(Guid userId);

    void Add(WebhookSubscription subscription);

    /// <summary>Every subscription of the account, newest first, for reading.</summary>
    Task<IReadOnlyList<WebhookSubscription>> ListAsync(Guid userId);

    /// <summary>Deletes a subscription of the account for good, its secret with it; false when there is none.</summary>
    Task<bool> RemoveAsync(Guid userId, Guid subscriptionId);

    /// <summary>Deletes every subscription of the account in the caller's transaction, their secrets with them.</summary>
    Task RemoveAllAsync(Guid userId);

    /// <summary>
    /// One page of active subscriptions in the order of their ids, starting after <paramref name="after"/>:
    /// those that listen to <paramref name="eventName"/> (null for any event) and, when given, belong to
    /// <paramref name="customerId"/>.
    /// </summary>
    Task<IReadOnlyList<WebhookSubscription>> PageAsync(string? eventName, Guid? customerId, Guid? after, int limit);
}
