using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Web;
using Element.Services.Notification.API.Webhooks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Element.Services.UnitTests.Notification;

/// <summary>An event for every subscriber: the subscription pages are walked, each hook gets one attempt.</summary>
public class WebhookBroadcastTests
{
    private const string PriceUpdated = "price.updated";

    [Fact]
    public async Task Broadcast_WalksEveryPage_AndDeliversToEachHookOnce()
    {
        var subscriptions = Subscriptions(WebhookFanout.BroadcastPageSize * 2 + 30);
        var identity = new PagedIdentity(subscriptions);
        var deliveries = new ConcurrentBag<string>();
        var fanout = Fanout(identity.Handle, request =>
        {
            deliveries.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        });

        var result = await fanout.BroadcastAsync(PriceUpdated, new { });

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
        var fanout = Fanout(
            _ =>
            {
                listCalls++;
                return Json(Enumerable.Range(0, 10).Select(i => new { url = $"https://8.8.8.8/hook/{i}", secret = "s", events = PriceUpdated }));
            },
            _ =>
            {
                Interlocked.Increment(ref delivered);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            });

        var result = await fanout.BroadcastAsync(PriceUpdated, new { });

        Assert.Equal(new BroadcastResult(Hooks: 10, Failed: 0, Paused: 0, Complete: true), result);
        Assert.Equal(1, listCalls);
        Assert.Equal(10, delivered);
    }

    [Theory]
    [InlineData(true, 2)]   // the same full page again: noticed when its last id repeats
    [InlineData(false, 1)]  // a full page without ids: there is no id to continue from
    public async Task Broadcast_StopsWhenThePagesDoNotAdvance(bool withIds, int expectedListCalls)
    {
        var page = Subscriptions(WebhookFanout.BroadcastPageSize)
            .Select(subscription => new { id = withIds ? subscription.Id : Guid.Empty, url = subscription.Url, secret = "s", events = PriceUpdated })
            .ToList();
        var listCalls = 0;
        var fanout = Fanout(
            _ =>
            {
                listCalls++;
                return Json(page);
            },
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));

        var result = await fanout.BroadcastAsync(PriceUpdated, new { });

        Assert.False(result.Complete);
        Assert.Equal(expectedListCalls, listCalls);
    }

    [Fact]
    public async Task Broadcast_GivesAFailingHookOneAttempt_AndCountsIt()
    {
        var subscriptions = Subscriptions(3);
        var attempts = new ConcurrentBag<string>();
        var failing = new Uri(subscriptions[1].Url).AbsolutePath;
        var fanout = Fanout(new PagedIdentity(subscriptions).Handle, request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            attempts.Add(path);
            return Task.FromResult(new HttpResponseMessage(path == failing ? HttpStatusCode.InternalServerError : HttpStatusCode.OK));
        });

        var result = await fanout.BroadcastAsync(PriceUpdated, new { });

        Assert.Equal(new BroadcastResult(Hooks: 3, Failed: 1, Paused: 0, Complete: true), result);
        Assert.Single(attempts, path => path == failing);
    }

    [Fact]
    public async Task Broadcast_WhenAPageCannotBeRead_ReportsItInsteadOfThrowing()
    {
        var identity = new PagedIdentity(Subscriptions(WebhookFanout.BroadcastPageSize + 5));
        var delivered = 0;
        var fanout = Fanout(
            request => identity.Requests.Count == 1
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))
                : identity.Handle(request),
            _ =>
            {
                Interlocked.Increment(ref delivered);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            });

        var result = await fanout.BroadcastAsync(PriceUpdated, new { });

        Assert.Equal(new BroadcastResult(Hooks: 100, Failed: 0, Paused: 0, Complete: false), result);
        Assert.Equal(100, delivered);
    }

    [Fact]
    public async Task Broadcast_KeepsAtMostTwentyDeliveriesInFlight()
    {
        var inFlight = 0;
        var most = 0;
        var fanout = Fanout(new PagedIdentity(Subscriptions(80)).Handle, async _ =>
        {
            var now = Interlocked.Increment(ref inFlight);
            InterlockedMax(ref most, now);
            await Task.Delay(20);
            Interlocked.Decrement(ref inFlight);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });

        await fanout.BroadcastAsync(PriceUpdated, new { });

        Assert.InRange(most, 2, WebhookFanout.BroadcastParallelism);
    }

    [Fact]
    public async Task Broadcast_LeavesOutAHookThatKeepsFailing_ThenTriesItAgainAfterThePause()
    {
        var clock = new ManualClock();
        var subscriptions = Subscriptions(2);
        var dead = new Uri(subscriptions[0].Url).AbsolutePath;
        var deadAnswers = HttpStatusCode.BadGateway;
        var deadAttempts = 0;
        var fanout = Fanout(
            new PagedIdentity(subscriptions).Handle,
            request =>
            {
                if (request.RequestUri!.AbsolutePath != dead)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
                }

                deadAttempts++;
                return Task.FromResult(new HttpResponseMessage(deadAnswers));
            },
            clock);

        for (var i = 0; i < HookCoolOff.FailuresBeforePause; i++)
        {
            Assert.Equal(1, (await fanout.BroadcastAsync(PriceUpdated, new { })).Failed);
        }

        // Paused: the working hook still gets every delivery, the dead one none.
        var whilePaused = await fanout.BroadcastAsync(PriceUpdated, new { });
        Assert.Equal(new BroadcastResult(Hooks: 2, Failed: 0, Paused: 1, Complete: true), whilePaused);
        Assert.Equal(HookCoolOff.FailuresBeforePause, deadAttempts);

        // After the pause it gets one attempt; failing that pauses it again at once.
        clock.Now += HookCoolOff.Pause;
        Assert.Equal(1, (await fanout.BroadcastAsync(PriceUpdated, new { })).Failed);
        Assert.Equal(1, (await fanout.BroadcastAsync(PriceUpdated, new { })).Paused);
        Assert.Equal(HookCoolOff.FailuresBeforePause + 1, deadAttempts);

        // Once it answers again it is a hook like any other: a single later failure does not pause it.
        clock.Now += HookCoolOff.Pause;
        deadAnswers = HttpStatusCode.OK;
        Assert.Equal(new BroadcastResult(Hooks: 2, Failed: 0, Paused: 0, Complete: true), await fanout.BroadcastAsync(PriceUpdated, new { }));
        deadAnswers = HttpStatusCode.BadGateway;
        Assert.Equal(1, (await fanout.BroadcastAsync(PriceUpdated, new { })).Failed);
        Assert.Equal(1, (await fanout.BroadcastAsync(PriceUpdated, new { })).Failed);
    }

    private static WebhookFanout Fanout(
        Func<HttpRequestMessage, Task<HttpResponseMessage>> identity,
        Func<HttpRequestMessage, Task<HttpResponseMessage>> hooks,
        TimeProvider? clock = null)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(WebhookFanout.InternalClientName)).Returns(() => new HttpClient(new StubHandler(identity)));
        factory.Setup(f => f.CreateClient(WebhookFanout.PublicClientName)).Returns(() => new HttpClient(new StubHandler(hooks)));
        return new WebhookFanout(factory.Object, new ConfigurationBuilder().Build(), NullLogger<WebhookFanout>.Instance, clock);
    }

    /// <summary><paramref name="count"/> subscriptions in the order the identity service pages them: by id.</summary>
    private static List<Subscription> Subscriptions(int count) =>
        Enumerable.Range(0, count)
            .Select(_ => Guid.NewGuid())
            .Order()
            .Select(id => new Subscription(id, $"https://8.8.8.8/hook/{id:N}"))
            .ToList();

    private static Task<HttpResponseMessage> Json(object rows) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(rows) });

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }

    private sealed record Subscription(Guid Id, string Url);

    /// <summary>The identity service's internal list: pages by id, like the real one.</summary>
    private sealed class PagedIdentity(List<Subscription> subscriptions)
    {
        public List<System.Collections.Specialized.NameValueCollection> Requests { get; } = [];

        public Task<HttpResponseMessage> Handle(HttpRequestMessage request)
        {
            var query = HttpUtility.ParseQueryString(request.RequestUri!.Query);
            Requests.Add(query);
            var after = query["after"] is { } cursor ? Guid.Parse(cursor) : (Guid?)null;
            var start = after is null ? 0 : subscriptions.FindIndex(subscription => subscription.Id == after) + 1;
            var page = subscriptions
                .Skip(start)
                .Take(int.Parse(query["limit"] ?? "100"))
                .Select(subscription => new { id = subscription.Id, url = subscription.Url, secret = "s", events = PriceUpdated });
            return Json(page);
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }
}
