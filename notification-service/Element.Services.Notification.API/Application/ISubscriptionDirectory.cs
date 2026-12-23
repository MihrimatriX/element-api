using Element.Services.Notification.API.Domain;

namespace Element.Services.Notification.API.Application;

/// <summary>
/// Port: who wants to hear about an event. identity-service owns the subscriptions, so every event asks for them
/// again and a hook that was deleted gets nothing more. Both methods throw when the list cannot be read.
/// </summary>
public interface ISubscriptionDirectory
{
    /// <summary>The hooks of one customer for an event.</summary>
    Task<IReadOnlyList<WebhookSubscription>> OfCustomerAsync(string eventName, Guid customerId, CancellationToken ct);

    /// <summary>One page of everybody's hooks for an event, ordered by id: the first page, or the one after the hook <paramref name="after"/>.</summary>
    Task<IReadOnlyList<WebhookSubscription>> PageAsync(string eventName, Guid? after, int limit, CancellationToken ct);
}
