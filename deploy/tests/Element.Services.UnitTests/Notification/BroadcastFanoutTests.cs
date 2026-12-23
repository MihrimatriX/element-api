using System.Collections.Concurrent;
using System.Net;
using Element.Services.Notification.API.Application;
using Element.Services.Notification.API.Domain;

namespace Element.Services.UnitTests.Notification;

/// <summary>An event for every subscriber: the subscription pages are walked, each hook gets one attempt.</summary>
public class BroadcastFanoutTests
{
    private const string PriceUpdated = "price.updated";

    [Fact]
    public async Task Broadcast_WalksEveryPage_AndDeliversToEachHookOnce()
    {
        var subscriptions = WebhookPipeline.Subscriptions(BroadcastFanout.PageSize * 2 + 30);
        var identity = new PagedIdentity(subscriptions);
        var deliveries = new ConcurrentBag<string>();
        using var pipeline = new WebhookPipeline(identity.Handle, request =>
        {
            deliveries.Add(request.RequestUri!.AbsolutePath);
            return WebhookPipeline.Status(HttpStatusCode.NoContent);
        });

        var result = await pipeline.BroadcastAsync();

        Assert.Equal(new BroadcastResult(Hooks: 230, Failed: 0, Paused: 0, Complete: true), result);
        Assert.Equal(subscriptions.Select(subscription => new Uri(subscription.Url).AbsolutePath).Order(), deliveries.Order());

        // Three pages: the first from the start, each next one after the last id of the page before it.
        Assert.Equal(3, identity.Requests.Count);
        Assert.All(identity.Requests, request =>
        {
            Assert.Equal(PriceUpdated, request["event"]);
            Assert.Equal("100", request["limit"]);
        });
        Assert.Null(identity.Requests[0]["after"]);
        Assert.Equal(subscriptions[99].Id.ToString(), identity.Requests[1]["after"]);
        Assert.Equal(subscriptions[199].Id.ToString(), identity.Requests[2]["after"]);
    }

    [Fact]
    public async Task Broadcast_ToAnIdentityServiceThatDoesNotPageYet_DeliversItsListAndStops()
    {
        // The version before paging: ignores after and limit, sends at most 10 rows without ids.
        var listCalls = 0;
        var delivered = 0;
        using var pipeline = new WebhookPipeline(
            _ =>
            {
                listCalls++;
                return WebhookPipeline.Json(Enumerable.Range(0, 10).Select(i => new { url = $"https://8.8.8.8/hook/{i}", secret = "s", events = PriceUpdated }));
            },
            _ =>
            {
                Interlocked.Increment(ref delivered);
                return WebhookPipeline.Status(HttpStatusCode.NoContent);
            });

        var result = await pipeline.BroadcastAsync();

        Assert.Equal(new BroadcastResult(Hooks: 10, Failed: 0, Paused: 0, Complete: true), result);
        Assert.Equal(1, listCalls);
        Assert.Equal(10, delivered);
    }

    [Theory]
    [InlineData(true)]   // an identity-service that ignores "after"
    [InlineData(false)]  // one that sends no ids to go on from
    public async Task Broadcast_StopsWhenThePagesDoNotAdvance_WithoutDeliveringOneTwice(bool withIds)
    {
        var page = WebhookPipeline.Subscriptions(BroadcastFanout.PageSize)
            .Select(subscription => new { id = withIds ? subscription.Id : Guid.Empty, url = subscription.Url, secret = "s", events = PriceUpdated })
            .ToList();
        var listCalls = 0;
        var delivered = 0;
        using var pipeline = new WebhookPipeline(
            _ =>
            {
                listCalls++;
                return WebhookPipeline.Json(page);
            },
            _ =>
            {
                Interlocked.Increment(ref delivered);
                return WebhookPipeline.Status(HttpStatusCode.NoContent);
            });

        var result = await pipeline.BroadcastAsync();

        // Noticed when the last id of the second page repeats the first one's.
        Assert.Equal(new BroadcastResult(Hooks: 100, Failed: 0, Paused: 0, Complete: false), result);
        Assert.Equal(2, listCalls);
        Assert.Equal(100, delivered);
    }

    [Fact]
    public async Task Broadcast_GivesAFailingHookOneAttempt_AndCountsIt()
    {
        var subscriptions = WebhookPipeline.Subscriptions(3);
        var attempts = new ConcurrentBag<string>();
        var failing = new Uri(subscriptions[1].Url).AbsolutePath;
        using var pipeline = new WebhookPipeline(new PagedIdentity(subscriptions).Handle, request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            attempts.Add(path);
            return WebhookPipeline.Status(path == failing ? HttpStatusCode.InternalServerError : HttpStatusCode.OK);
        });

        var result = await pipeline.BroadcastAsync();

        Assert.Equal(new BroadcastResult(Hooks: 3, Failed: 1, Paused: 0, Complete: true), result);
        Assert.Single(attempts, path => path == failing);
    }

    [Fact]
    public async Task Broadcast_WhenAPageCannotBeRead_ReportsItInsteadOfThrowing()
    {
        var identity = new PagedIdentity(WebhookPipeline.Subscriptions(BroadcastFanout.PageSize + 5));
        var delivered = 0;
        using var pipeline = new WebhookPipeline(
            request => identity.Requests.Count == 1
                ? WebhookPipeline.Status(HttpStatusCode.ServiceUnavailable)
                : identity.Handle(request),
            _ =>
            {
                Interlocked.Increment(ref delivered);
                return WebhookPipeline.Status(HttpStatusCode.NoContent);
            });

        var result = await pipeline.BroadcastAsync();

        Assert.Equal(new BroadcastResult(Hooks: 100, Failed: 0, Paused: 0, Complete: false), result);
        Assert.Equal(100, delivered);
    }

    [Fact]
    public async Task Broadcast_KeepsAtMostTwentyDeliveriesInFlight()
    {
        var inFlight = 0;
        var most = 0;
        using var pipeline = new WebhookPipeline(new StubHandler(new PagedIdentity(WebhookPipeline.Subscriptions(80)).Handle), new StubHandler(async (_, _) =>
        {
            var now = Interlocked.Increment(ref inFlight);
            InterlockedMax(ref most, now);
            await Task.Delay(20);
            Interlocked.Decrement(ref inFlight);
            return WebhookPipeline.Status(HttpStatusCode.NoContent);
        }));

        await pipeline.BroadcastAsync();

        Assert.InRange(most, 2, BroadcastFanout.Parallelism);
    }

    [Fact]
    public async Task Broadcast_ToAHookThatDoesNotAnswer_DoesNotHoldBackTheNextPages()
    {
        var subscriptions = WebhookPipeline.Subscriptions(BroadcastFanout.PageSize * 2 + 30);
        var slow = new Uri(subscriptions[0].Url).AbsolutePath;
        var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var others = new CountdownEvent(subscriptions.Count - 1);
        using var pipeline = new WebhookPipeline(new StubHandler(new PagedIdentity(subscriptions).Handle), new StubHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == slow)
            {
                return release.Task;
            }

            others.Signal();
            return Task.FromResult(WebhookPipeline.Status(HttpStatusCode.NoContent));
        }));

        var round = pipeline.BroadcastAsync();

        Assert.True(others.Wait(TimeSpan.FromSeconds(10)), $"{others.CurrentCount} hooks waited for one that did not answer");
        Assert.False(round.IsCompleted);
        release.SetResult(WebhookPipeline.Status(HttpStatusCode.GatewayTimeout));
        Assert.Equal(new BroadcastResult(Hooks: 230, Failed: 1, Paused: 0, Complete: true), await round);
    }

    [Fact]
    public async Task Broadcast_CutOffByAShutdown_Throws_AndCountsNothingAgainstTheHook()
    {
        using var stopping = new CancellationTokenSource();
        var shutdown = true;
        using var pipeline = new WebhookPipeline(
            new StubHandler(new PagedIdentity(WebhookPipeline.Subscriptions(1)).Handle),
            new StubHandler(async (_, ct) =>
            {
                if (shutdown)
                {
                    await stopping.CancelAsync();
                    ct.ThrowIfCancellationRequested();
                }

                return WebhookPipeline.Status(HttpStatusCode.BadGateway);
            }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pipeline.BroadcastAsync(stopping.Token));

        // Three real failures pause a hook; the one that was cut off is not among them.
        shutdown = false;
        for (var i = 0; i < HookCoolOff.FailuresBeforePause; i++)
        {
            Assert.Equal(1, (await pipeline.BroadcastAsync()).Failed);
        }

        Assert.Equal(1, (await pipeline.BroadcastAsync()).Paused);
    }

    [Fact]
    public async Task Broadcast_LeavesOutAHookThatKeepsFailing_ThenTriesItAgainAfterThePause()
    {
        var clock = new ManualClock();
        var subscriptions = WebhookPipeline.Subscriptions(2);
        var dead = new Uri(subscriptions[0].Url).AbsolutePath;
        var deadAnswers = HttpStatusCode.BadGateway;
        var deadAttempts = 0;
        using var pipeline = new WebhookPipeline(
            new PagedIdentity(subscriptions).Handle,
            request =>
            {
                if (request.RequestUri!.AbsolutePath != dead)
                {
                    return WebhookPipeline.Status(HttpStatusCode.OK);
                }

                deadAttempts++;
                return WebhookPipeline.Status(deadAnswers);
            },
            clock);

        for (var i = 0; i < HookCoolOff.FailuresBeforePause; i++)
        {
            Assert.Equal(1, (await pipeline.BroadcastAsync()).Failed);
        }

        // Paused: the working hook still gets every delivery, the dead one none.
        var whilePaused = await pipeline.BroadcastAsync();
        Assert.Equal(new BroadcastResult(Hooks: 2, Failed: 0, Paused: 1, Complete: true), whilePaused);
        Assert.Equal(HookCoolOff.FailuresBeforePause, deadAttempts);

        // After the pause it gets one attempt; failing that pauses it again at once.
        clock.Now += HookCoolOff.Pause;
        Assert.Equal(1, (await pipeline.BroadcastAsync()).Failed);
        Assert.Equal(1, (await pipeline.BroadcastAsync()).Paused);
        Assert.Equal(HookCoolOff.FailuresBeforePause + 1, deadAttempts);

        // Once it answers again it is a hook like any other: a single later failure does not pause it.
        clock.Now += HookCoolOff.Pause;
        deadAnswers = HttpStatusCode.OK;
        Assert.Equal(new BroadcastResult(Hooks: 2, Failed: 0, Paused: 0, Complete: true), await pipeline.BroadcastAsync());
        deadAnswers = HttpStatusCode.BadGateway;
        Assert.Equal(1, (await pipeline.BroadcastAsync()).Failed);
        Assert.Equal(1, (await pipeline.BroadcastAsync()).Failed);
    }

    [Theory]
    [InlineData(2.001, 3)] // three rounds, then left out
    [InlineData(2.0, 5)]
    public async Task Broadcast_LeavesOutAHookThatIsAlwaysTooSlow_EvenWhenItAnswers200(double seconds, int expectedDeliveries)
    {
        var clock = new ManualClock();
        var delivered = 0;
        using var pipeline = new WebhookPipeline(new PagedIdentity(WebhookPipeline.Subscriptions(1)).Handle, _ =>
        {
            delivered++;
            clock.Now += TimeSpan.FromSeconds(seconds);
            return WebhookPipeline.Status(HttpStatusCode.OK);
        }, clock);

        for (var i = 0; i < 5; i++)
        {
            await pipeline.BroadcastAsync();
        }

        Assert.Equal(expectedDeliveries, delivered);
    }

    [Fact]
    public async Task Broadcast_ReportsASlowAnswer_AsDeliveredButSlow_AndForgetsItAfterAQuickOne()
    {
        var clock = new ManualClock();
        var takes = BroadcastFanout.SlowAnswer * 1.5;
        using var pipeline = new WebhookPipeline(new PagedIdentity(WebhookPipeline.Subscriptions(1)).Handle, _ =>
        {
            clock.Now += takes;
            return WebhookPipeline.Status(HttpStatusCode.OK);
        }, clock);
        var slow = new BroadcastResult(Hooks: 1, Failed: 0, Paused: 0, Complete: true, Slow: 1);

        Assert.Equal(slow, await pipeline.BroadcastAsync());
        Assert.Equal(slow, await pipeline.BroadcastAsync());
        takes = TimeSpan.Zero;
        Assert.Equal(slow with { Slow = 0 }, await pipeline.BroadcastAsync());

        // The quick answer started the count anew, so it takes three more slow ones, and then one after the pause.
        takes = BroadcastFanout.SlowAnswer * 1.5;
        for (var i = 0; i < HookCoolOff.FailuresBeforePause; i++)
        {
            Assert.Equal(slow, await pipeline.BroadcastAsync());
        }

        Assert.Equal(slow with { Slow = 0, Paused = 1 }, await pipeline.BroadcastAsync());
        clock.Now += HookCoolOff.Pause;
        Assert.Equal(slow, await pipeline.BroadcastAsync());
        Assert.Equal(slow with { Slow = 0, Paused = 1 }, await pipeline.BroadcastAsync());
    }

    [Fact]
    public async Task Broadcast_CountsAHookThatTimesOut_AsFailed_NotAsSlowToo()
    {
        var clock = new ManualClock();
        using var pipeline = new WebhookPipeline(new PagedIdentity(WebhookPipeline.Subscriptions(1)).Handle, _ =>
        {
            clock.Now += TimeSpan.FromSeconds(4);
            throw new TaskCanceledException();
        }, clock);

        Assert.Equal(new BroadcastResult(Hooks: 1, Failed: 1, Paused: 0, Complete: true, Slow: 0), await pipeline.BroadcastAsync());
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override DateTimeOffset GetUtcNow() => Now;

        public override long GetTimestamp() => Now.Ticks;
    }
}
