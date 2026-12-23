using System.Runtime.CompilerServices;
using Element.Services.Notification.API.Domain;

namespace Element.Services.Notification.API.Application;

/// <summary>
/// Delivers an event to every subscriber of every customer. Meant for events that the next one replaces within
/// seconds, so nothing is repeated: a hook gets one attempt, a subscription page that cannot be read ends the
/// round, and a hook that keeps failing or keeps answering slowly is left out for a while (<see cref="HookCoolOff"/>).
/// </summary>
public sealed class BroadcastFanout(
    ISubscriptionDirectory directory,
    IWebhookSender sender,
    HookCoolOff coolOff,
    TimeProvider clock,
    ILogger<BroadcastFanout> logger)
{
    /// <summary>Subscriptions read at a time.</summary>
    public const int PageSize = 100;

    /// <summary>Attempts in flight at the same time.</summary>
    public const int Parallelism = 20;

    /// <summary>
    /// An answer that takes longer than this counts against its hook like a failed one, even when it is a 200. The next
    /// round starts when this one is over, so hooks that are slow every time would make everybody's prices late.
    /// </summary>
    public static readonly TimeSpan SlowAnswer = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Runs one round and says what it did; only a cancelled <paramref name="ct"/> throws. The next page is read as
    /// soon as an attempt slot is free, so a slow hook costs one of the <see cref="Parallelism"/> slots and does not
    /// hold back the pages after its own.
    /// </summary>
    public async Task<BroadcastResult> PublishAsync(WebhookMessage message, CancellationToken ct)
    {
        var hooks = 0;
        var failed = 0;
        var paused = 0;
        var slow = 0;
        var complete = false;

        await Parallel.ForEachAsync(
            SubscribersAsync(),
            new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = ct },
            async (hook, token) =>
            {
                if (coolOff.IsPaused(hook.Id))
                {
                    Interlocked.Increment(ref paused);
                    return;
                }

                var started = clock.GetTimestamp();
                if (await sender.SendAsync(hook, message, token) == DeliveryOutcome.Failed)
                {
                    Interlocked.Increment(ref failed);
                    coolOff.Failed(hook.Id);
                }
                else if (clock.GetElapsedTime(started) > SlowAnswer)
                {
                    Interlocked.Increment(ref slow);
                    coolOff.Failed(hook.Id);
                }
                else
                {
                    coolOff.Succeeded(hook.Id);
                }
            });
        return new BroadcastResult(hooks, failed, paused, complete, slow);

        async IAsyncEnumerable<WebhookSubscription> SubscribersAsync([EnumeratorCancellation] CancellationToken token = default)
        {
            Guid? after = null;
            while (true)
            {
                IReadOnlyList<WebhookSubscription> page;
                try
                {
                    page = await directory.PageAsync(message.EventName, after, PageSize, token);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Subscriptions for {Event} could not be read after {Hooks} hooks; the rest miss this delivery", message.EventName, hooks);
                    yield break;
                }

                // Pages are ordered by id, so each one ends further on than the page before it. A directory that
                // sends the same page again, or no ids to go on from, would keep this loop running for ever.
                Guid? last = page.Count > 0 ? page[^1].Id : null;
                if (last is not null && last == after)
                {
                    logger.LogWarning("Subscription pages for {Event} do not advance; stopped after {Hooks} hooks", message.EventName, hooks);
                    yield break;
                }

                hooks += page.Count;
                foreach (var hook in page)
                {
                    yield return hook;
                }

                if (page.Count < PageSize)
                {
                    complete = true;
                    yield break;
                }

                after = last;
            }
        }
    }
}

/// <summary>
/// What one round did: how many subscribed hooks it saw, how many of their deliveries failed, how many hooks were left
/// out (paused), whether it reached the last subscription page, and how many deliveries arrived but were answered slowly.
/// </summary>
public readonly record struct BroadcastResult(int Hooks, int Failed, int Paused, bool Complete, int Slow = 0);
