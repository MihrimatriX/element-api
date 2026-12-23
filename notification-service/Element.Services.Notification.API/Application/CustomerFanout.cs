using System.Collections.Concurrent;
using Element.Services.Notification.API.Domain;

namespace Element.Services.Notification.API.Application;

/// <summary>
/// Delivers an event that belongs to one customer to that customer's hooks. The event should arrive, so a failed
/// attempt is repeated once; and it is private, so nobody else's hooks are ever asked for. A hook that keeps failing
/// (<see cref="HookCoolOff"/>) keeps at most <see cref="MaxEventsForAFailingHook"/> events busy: the service works on
/// a limited number of events at a time, and one customer's dead endpoint must not use them all.
/// </summary>
public sealed class CustomerFanout(
    ISubscriptionDirectory directory,
    IWebhookSender sender,
    HookCoolOff coolOff,
    TimeProvider clock,
    ILogger<CustomerFanout> logger)
{
    /// <summary>Hooks one event is delivered to at most; identity-service lets an account have as many.</summary>
    public const int MaxHooksPerEvent = 10;

    /// <summary>
    /// Events of one customer that may wait for a hook that keeps failing. They get their two attempts as always, so
    /// what an order or two sends while the customer's server restarts is not lost, and the first delivery that works
    /// ends the limit. Further events in progress at the same time give that hook up.
    /// </summary>
    public const int MaxEventsForAFailingHook = 8;

    /// <summary>The pause before the second and last attempt.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(10);

    // How many events of each customer are in progress. A customer without any has no entry.
    private readonly ConcurrentDictionary<Guid, int> _inProgress = new();

    /// <summary>
    /// Returns when every hook got the message or was given up. Throws when the subscriptions cannot be read
    /// (nothing has been sent then) or when <paramref name="ct"/> is cancelled: in both cases the broker keeps the
    /// event and hands it over again.
    /// </summary>
    public async Task PublishAsync(WebhookMessage message, Guid customerId, CancellationToken ct)
    {
        var hooks = await directory.OfCustomerAsync(message.EventName, customerId, ct);
        if (hooks.Count > MaxHooksPerEvent)
        {
            logger.LogWarning("Customer {CustomerId} has {Count} hooks for {Event}; delivering to {Max}",
                customerId, hooks.Count, message.EventName, MaxHooksPerEvent);
        }

        var mayWait = _inProgress.AddOrUpdate(customerId, 1, (_, events) => events + 1) <= MaxEventsForAFailingHook;
        try
        {
            // At the same time, so one event costs what its slowest hook costs (4 s + 10 s + 4 s) and not the sum.
            await Task.WhenAll(hooks.Take(MaxHooksPerEvent).Select(hook => DeliverAsync(hook, message, mayWait, ct)));
        }
        finally
        {
            _inProgress.AddOrUpdate(customerId, 0, (_, events) => events - 1);
            _inProgress.TryRemove(new KeyValuePair<Guid, int>(customerId, 0)); // only while it still is 0
        }
    }

    private async Task DeliverAsync(WebhookSubscription hook, WebhookMessage message, bool mayWait, CancellationToken ct)
    {
        if (await TryAsync())
        {
            return;
        }

        if (mayWait || !coolOff.IsPaused(hook.Id))
        {
            // The broker message stays unacknowledged while its second attempt is pending.
            await Task.Delay(RetryDelay, clock, ct);
            if (await TryAsync())
            {
                return;
            }
        }

        logger.LogWarning("{Event} {DeliveryId} did not reach {Hook} and is not sent to it again", message.EventName, message.DeliveryId, hook);

        async Task<bool> TryAsync()
        {
            if (!mayWait && coolOff.IsPaused(hook.Id))
            {
                return false;
            }

            if (await sender.SendAsync(hook, message, ct) == DeliveryOutcome.Failed)
            {
                coolOff.Failed(hook.Id);
                return false;
            }

            coolOff.Succeeded(hook.Id);
            return true;
        }
    }
}
