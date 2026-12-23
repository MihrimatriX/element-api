using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Core.Entities;

namespace Element.Services.Identity.Core.Application;

/// <summary>What registering a webhook came to.</summary>
public abstract record RegisterWebhookOutcome
{
    private RegisterWebhookOutcome()
    {
    }

    public sealed record Registered(WebhookSubscription Subscription) : RegisterWebhookOutcome;

    /// <summary>The address or the signing secret is missing.</summary>
    public sealed record Incomplete : RegisterWebhookOutcome;

    /// <summary>Not a public https address (<see cref="WebhookUrl"/>).</summary>
    public sealed record UnacceptableUrl : RegisterWebhookOutcome;

    public sealed record NoSupportedEvent : RegisterWebhookOutcome;

    /// <summary>The account already holds <see cref="WebhookSubscription.MaxActivePerUser"/> active subscriptions.</summary>
    public sealed record LimitReached : RegisterWebhookOutcome;

    /// <summary>The account is gone or its password changed after the access token was issued.</summary>
    public sealed record StaleSession : RegisterWebhookOutcome;
}

/// <summary>Webhook subscriptions of a user, and the lists notification-service delivers from.</summary>
public sealed class WebhookService(IWebhookRepository webhooks, IAccounts accounts, ITransactions transactions, TimeProvider clock)
{
    /// <summary>Rows in one page when notification-service does not ask for a size.</summary>
    public const int DefaultPageSize = 100;

    /// <summary>The largest page it can ask for.</summary>
    public const int MaxPageSize = 200;

    /// <summary>
    /// Stores a subscription; the cap is counted under the account lock. The stamp is compared again under it: a
    /// password change that finished while this request waited must not be followed by a webhook of the old session.
    /// </summary>
    public async Task<RegisterWebhookOutcome> RegisterAsync(
        Guid userId, string? sessionSecurityStamp, string? url, string? secret, IEnumerable<string?>? events)
    {
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(secret))
        {
            return new RegisterWebhookOutcome.Incomplete();
        }

        if (WebhookUrl.From(url) is not { } address)
        {
            return new RegisterWebhookOutcome.UnacceptableUrl();
        }

        if (WebhookEvents.From(events) is not { } wanted)
        {
            return new RegisterWebhookOutcome.NoSupportedEvent();
        }

        await using var transaction = await transactions.BeginAsync();
        var account = await accounts.LockAsync(userId);
        if (account is null || account.SecurityStamp != sessionSecurityStamp)
        {
            return new RegisterWebhookOutcome.StaleSession();
        }

        if (!WebhookSubscription.CanAddAnother(await webhooks.CountActiveAsync(userId)))
        {
            return new RegisterWebhookOutcome.LimitReached();
        }

        var subscription = WebhookSubscription.Create(userId, address, secret, wanted, clock.GetUtcNow().UtcDateTime);
        webhooks.Add(subscription);
        await transaction.CommitAsync();
        return new RegisterWebhookOutcome.Registered(subscription);
    }

    /// <summary>The active subscriptions of the user, newest first.</summary>
    public async Task<IReadOnlyList<WebhookSubscription>> ListAsync(Guid userId) =>
        [.. (await webhooks.ListAsync(userId)).Where(subscription => subscription.IsActive)];

    /// <summary>Deletes a subscription of the user; false when the user has none with that id.</summary>
    public Task<bool> RemoveAsync(Guid userId, Guid subscriptionId) => webhooks.RemoveAsync(userId, subscriptionId);

    /// <summary>
    /// One page of the subscriptions that want an event, ordered by id and starting after <paramref name="after"/>.
    /// An order belongs to one customer, so its updates are only listed for that customer; without one, and for
    /// an event that does not exist, the page is empty. A blank event name lists every subscription.
    /// </summary>
    public async Task<IReadOnlyList<WebhookSubscription>> PageForEventAsync(string? eventText, Guid? customerId, Guid? after, int? limit)
    {
        var anyEvent = string.IsNullOrWhiteSpace(eventText);
        var eventName = WebhookEvents.NameOf(eventText);
        var ofOneCustomer = eventName == WebhookEvents.OrderUpdated;
        if ((!anyEvent && eventName is null) || (ofOneCustomer && (customerId is null || customerId == Guid.Empty)))
        {
            return [];
        }

        return await webhooks.PageAsync(
            eventName,
            ofOneCustomer ? customerId : null,
            after,
            limit is { } requested ? Math.Clamp(requested, 1, MaxPageSize) : DefaultPageSize);
    }
}
