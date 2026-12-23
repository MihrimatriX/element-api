using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Element.Services.Notification.API.Application;
using Element.Services.Notification.API.Consumers;
using Element.Services.Notification.API.Contracts;
using Element.Services.Notification.API.Domain;
using Element.Shared.Events;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Element.Services.UnitTests.Notification;

/// <summary>An event that belongs to one customer: only their hooks, two attempts, and never lost without a word.</summary>
public class CustomerFanoutTests
{
    private static readonly Guid Customer = Guid.NewGuid();

    [Fact]
    public async Task OnlyTheHooksOfThatCustomer_AreAskedFor_WithTheInternalKey()
    {
        HttpRequestMessage? asked = null;
        using var pipeline = new WebhookPipeline(new StubHandler(request =>
        {
            asked = request;
            return WebhookPipeline.Json(Array.Empty<object>());
        }), StubHandler.Accepting);

        await pipeline.PublishAsync(WebhookPipeline.OrderUpdate(), Customer, default);

        Assert.Equal($"http://identity.test:8080/api/v1/internal/webhooks?event=order.updated&customerId={Customer}", asked!.RequestUri!.ToString());
        Assert.Equal("internal-key", asked.Headers.GetValues("INTERNAL_API_KEY").Single());
    }

    [Fact]
    public async Task OneEventReachesAtMostTheHookCap()
    {
        var delivered = 0;
        using var pipeline = new WebhookPipeline(Identity(CustomerFanout.MaxHooksPerEvent + 5), new StubHandler(_ =>
        {
            Interlocked.Increment(ref delivered);
            return WebhookPipeline.Status(HttpStatusCode.NoContent);
        }));

        await pipeline.PublishAsync(WebhookPipeline.OrderUpdate(), Customer, default);

        Assert.Equal(CustomerFanout.MaxHooksPerEvent, delivered);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, 2)]
    [InlineData(HttpStatusCode.InternalServerError, 2)] // the second attempt is the last one
    public async Task AFailedAttempt_IsRepeatedOnce_AfterTheDelay(HttpStatusCode secondAnswer, int expectedAttempts)
    {
        var clock = new InstantClock();
        var deliveryIds = new List<string>();
        using var pipeline = new WebhookPipeline(Identity(1), new StubHandler(request =>
        {
            deliveryIds.Add(request.Headers.GetValues("X-Element-Delivery").Single());
            return WebhookPipeline.Status(deliveryIds.Count == 1 ? HttpStatusCode.BadGateway : secondAnswer);
        }), clock);

        await pipeline.PublishAsync(WebhookPipeline.OrderUpdate(), Customer, default);

        Assert.Equal(expectedAttempts, deliveryIds.Count);
        Assert.Single(deliveryIds.Distinct());
        Assert.Equal([TimeSpan.FromSeconds(10)], clock.Delays);
    }

    [Fact]
    public async Task ADeliveryThatWorks_IsNotRepeated()
    {
        var clock = new InstantClock();
        var attempts = 0;
        using var pipeline = new WebhookPipeline(Identity(1), new StubHandler(_ =>
        {
            attempts++;
            return WebhookPipeline.Status(HttpStatusCode.NoContent);
        }), clock);

        await pipeline.PublishAsync(WebhookPipeline.OrderUpdate(), Customer, default);

        Assert.Equal(1, attempts);
        Assert.Empty(clock.Delays);
    }

    [Fact]
    public async Task AHookThatDoesNotAnswer_DoesNotHoldBackTheCustomersOtherHooks()
    {
        var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var others = new CountdownEvent(4);
        var first = 0;
        using var pipeline = new WebhookPipeline(Identity(5), new StubHandler((_, _) =>
        {
            if (Interlocked.Exchange(ref first, 1) == 0)
            {
                return release.Task;
            }

            others.Signal();
            return Task.FromResult(WebhookPipeline.Status(HttpStatusCode.NoContent));
        }));

        var publishing = pipeline.PublishAsync(WebhookPipeline.OrderUpdate(), Customer, default);

        Assert.True(others.Wait(TimeSpan.FromSeconds(10)), "the other hooks waited for the slow one");
        Assert.False(publishing.IsCompleted);
        release.SetResult(WebhookPipeline.Status(HttpStatusCode.NoContent));
        await publishing;
    }

    [Fact]
    public async Task EveryAttemptCarriesTheSameDeliveryId_SoReceiversCanDropRedeliveries()
    {
        var seen = new List<string>();
        using var pipeline = new WebhookPipeline(Identity(1), new StubHandler(request =>
        {
            seen.Add(request.Headers.GetValues("X-Element-Delivery").Single());
            return WebhookPipeline.Status(HttpStatusCode.NoContent);
        }));
        var messageId = Guid.NewGuid();

        // The broker redelivers the same message (same id) after a crash: both deliveries carry one id.
        await pipeline.PublishAsync(WebhookPipeline.OrderUpdate(messageId), Customer, default);
        await pipeline.PublishAsync(WebhookPipeline.OrderUpdate(messageId), Customer, default);

        Assert.Equal([messageId.ToString(), messageId.ToString()], seen);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)] // a wrong internal key, in the words of either version of identity-service
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task SubscriptionLookupFailureThrowsSoTheEventIsRetried(HttpStatusCode answer)
    {
        var delivered = 0;
        using var pipeline = new WebhookPipeline(
            new StubHandler(_ => WebhookPipeline.Status(answer)),
            new StubHandler(_ =>
            {
                delivered++;
                return WebhookPipeline.Status(HttpStatusCode.NoContent);
            }));

        await Assert.ThrowsAsync<HttpRequestException>(() => pipeline.PublishAsync(WebhookPipeline.OrderUpdate(), Customer, default));

        Assert.Equal(0, delivered);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task AnAttemptThatAShutdownCutsOff_Throws_SoTheBrokerKeepsTheEvent(int cutOffAttempt)
    {
        using var stopping = new CancellationTokenSource();
        var attempts = 0;
        using var pipeline = new WebhookPipeline(Identity(1), new StubHandler(async (_, ct) =>
        {
            if (++attempts == cutOffAttempt)
            {
                await stopping.CancelAsync();
                ct.ThrowIfCancellationRequested();
            }

            return WebhookPipeline.Status(HttpStatusCode.BadGateway);
        }), new InstantClock());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            pipeline.PublishAsync(WebhookPipeline.OrderUpdate(), Customer, stopping.Token));

        Assert.Equal(cutOffAttempt, attempts);
    }

    [Fact]
    public async Task Consumer_SendsTheStatusToTheOrdersCustomer_AndNobodyWithoutOne()
    {
        var asked = new ConcurrentQueue<string>();
        var bodies = new ConcurrentQueue<(string Body, string DeliveryId)>();
        using var webhooks = new WebhookPipeline(
            new StubHandler(request =>
            {
                asked.Enqueue(request.RequestUri!.Query);
                return WebhookPipeline.Json(new[] { new { id = Guid.NewGuid(), url = "https://8.8.8.8/hook", secret = "s" } });
            }),
            new StubHandler(async (request, ct) =>
            {
                bodies.Enqueue((await request.Content!.ReadAsStringAsync(ct), request.Headers.GetValues("X-Element-Delivery").Single()));
                return WebhookPipeline.Status(HttpStatusCode.NoContent);
            }));
        var provider = new ServiceCollection()
            .AddSingleton(webhooks.Customer)
            .AddSingleton<TimeProvider>(new InstantClock())
            .AddLogging()
            .AddMassTransitTestHarness(bus =>
            {
                bus.AddConsumer<UpdateOrderStatusConsumer>();
                // A wait ends at once when its message is seen; the short default gives up too soon on a busy build machine.
                bus.SetTestTimeouts(testTimeout: WebhookPipeline.Limit, testInactivityTimeout: WebhookPipeline.Limit);
            })
            .BuildServiceProvider(true);
        await using var stop = new LimitedStop(provider);
        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start().WaitAsync(WebhookPipeline.Limit);
        var order = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
        var messageId = Guid.NewGuid();

        await harness.Bus.Publish(new UpdateOrderStatusEvent(order, "Processing", null));
        await harness.Bus.Publish(new UpdateOrderStatusEvent(order, "Processing", null, CustomerId: Guid.Empty));
        await harness.Bus.Publish(new UpdateOrderStatusEvent(order, "Completed", null, "TRK-1", Customer), context => context.MessageId = messageId);
        Assert.True(await harness.Consumed.Any<UpdateOrderStatusEvent>(update => update.Context.MessageId == messageId).WaitAsync(WebhookPipeline.Limit));
        await harness.Stop().WaitAsync(WebhookPipeline.Limit);

        Assert.Equal([$"?event=order.updated&customerId={Customer}"], asked);
        // Customers parse these names; Timestamp is the clock below in unix seconds.
        Assert.Equal(
            [("""{"OrderId":"0f8fad5b-d9cb-469f-a165-70867728950e","Status":"Completed","ErrorMessage":null,"TrackingNumber":"TRK-1","Timestamp":1796032800}""", messageId.ToString())],
            bodies);
    }

    [Fact]
    public void OrderPayload_IsSentWithTheseNames() =>
        Assert.Equal(
            """{"OrderId":"0f8fad5b-d9cb-469f-a165-70867728950e","Status":"Failed","ErrorMessage":"no stock","TrackingNumber":null,"Timestamp":1796032800}""",
            JsonSerializer.Serialize((object)OrderUpdatedPayload.From(
                new UpdateOrderStatusEvent(Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e"), "Failed", "no stock", CustomerId: Customer),
                new InstantClock().GetUtcNow())));

    [Fact]
    public async Task AHookThatKeepsFailing_KeepsAFewEventsBusy_AndTheOthersAreDoneAtOnce()
    {
        var server = new HoldableServer();
        using var pipeline = await WithAFailingHookAsync(server);
        server.Hold();

        var burst = Publish(pipeline, 20);

        await UntilAsync(() => burst.Count(event_ => event_.IsCompletedSuccessfully) == 12, "12 of the 20 events done");
        Assert.Equal(CustomerFanout.MaxEventsForAFailingHook, server.Held);

        // The places are counted per customer: somebody else's event is not among those that have to make room.
        var other = pipeline.PublishAsync(WebhookPipeline.OrderUpdate(), Guid.NewGuid(), default);
        await UntilAsync(() => server.Held == CustomerFanout.MaxEventsForAFailingHook + 1, "the other customer's attempt");

        server.Release(HttpStatusCode.NoContent);
        await Task.WhenAll([.. burst, other]);
    }

    [Fact]
    public async Task AHookThatWorksAgain_GetsEveryEventAgain_WithoutWaitingForAnything()
    {
        var server = new HoldableServer();
        using var pipeline = await WithAFailingHookAsync(server);
        server.Answer = HttpStatusCode.NoContent;

        await pipeline.PublishAsync(WebhookPipeline.OrderUpdate(), Customer, default); // the clock stands still
        server.Hold();
        var burst = Publish(pipeline, 20);

        await UntilAsync(() => server.Held == 20, "an attempt for each of the 20 events");
        server.Release(HttpStatusCode.NoContent);
        await Task.WhenAll(burst);
    }

    [Fact]
    public async Task AFewEventsAtATime_GetTheirSecondAttempt_HoweverOftenTheHookFailed()
    {
        // What one order sends while its customer's server restarts: nothing of it may be lost.
        var server = new HoldableServer();
        using var pipeline = await WithAFailingHookAsync(server);
        var before = server.Requests;
        server.Hold();
        var few = Publish(pipeline, CustomerFanout.MaxEventsForAFailingHook);
        await UntilAsync(() => server.Held == few.Length, "the first attempts");

        server.Release(HttpStatusCode.BadGateway, thenAnswer: HttpStatusCode.NoContent);
        await Task.WhenAll(few);

        Assert.Equal(few.Length * 2, server.Requests - before);
    }

    [Fact]
    public async Task ABurstThatFindsItsHookDead_WaitsForASecondAttemptWithAFewEventsOnly()
    {
        var clock = new InstantClock();
        var server = new HoldableServer();
        using var pipeline = new WebhookPipeline(Identity(1), server.Handler, clock);
        server.Hold();
        var burst = Publish(pipeline, 64);
        await UntilAsync(() => server.Held == 64, "the first attempts");

        server.Release(HttpStatusCode.GatewayTimeout);
        await Task.WhenAll(burst);

        // The first eight, and at most two whose failure came before the third one in a row.
        Assert.InRange(clock.Delays.Count, CustomerFanout.MaxEventsForAFailingHook, CustomerFanout.MaxEventsForAFailingHook + HookCoolOff.FailuresBeforePause - 1);
    }

    [Fact]
    public async Task AFailingHook_CostsTheCustomersOtherHooksNothing()
    {
        var subscriptions = WebhookPipeline.Subscriptions(2);
        var dead = new HoldableServer();
        var working = new HoldableServer { Answer = HttpStatusCode.NoContent };
        using var pipeline = new WebhookPipeline(Identity(subscriptions), new StubHandler((request, ct) =>
            (request.RequestUri!.ToString() == subscriptions[0].Url ? dead : working).AnswerAsync(ct)), new InstantClock());
        await Task.WhenAll(Publish(pipeline, 2));
        dead.Hold();

        var burst = Publish(pipeline, 20);

        await UntilAsync(() => working.Requests == 22, "the working hook's 22 events");
        dead.Release(HttpStatusCode.NoContent);
        await Task.WhenAll(burst);
    }

    [Fact]
    public async Task EventsThatAShutdownCutsOff_GiveTheirPlacesBack()
    {
        var server = new HoldableServer();
        using var pipeline = await WithAFailingHookAsync(server);
        using var stopping = new CancellationTokenSource();
        server.Hold();
        var cutOff = Publish(pipeline, CustomerFanout.MaxEventsForAFailingHook, stopping.Token);
        await UntilAsync(() => server.Held == cutOff.Length, "the first attempts");
        await stopping.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.WhenAll(cutOff));

        var next = Publish(pipeline, CustomerFanout.MaxEventsForAFailingHook);

        await UntilAsync(() => server.Held == cutOff.Length + next.Length, "an attempt for each of the next events");
        server.Release(HttpStatusCode.NoContent);
        await Task.WhenAll(next);
    }

    [Fact]
    public async Task WhatAHookDoesWithPrices_IsNotHeldAgainstItsOrders()
    {
        // One hook for both events that refuses every price: its order updates still go out, all of them.
        var subscriptions = WebhookPipeline.Subscriptions(1);
        var server = new HoldableServer();
        using var pipeline = new WebhookPipeline(Identity(subscriptions), server.Handler, new InstantClock());
        for (var i = 0; i < HookCoolOff.FailuresBeforePause; i++)
        {
            await pipeline.BroadcastAsync();
        }

        Assert.Equal(1, (await pipeline.BroadcastAsync()).Paused);
        server.Hold();
        var burst = Publish(pipeline, 20);

        await UntilAsync(() => server.Held == 20, "an attempt for each of the 20 events");
        server.Release(HttpStatusCode.NoContent);
        await Task.WhenAll(burst);
    }

    [Theory]
    [InlineData(1)]  // two attempts failed
    [InlineData(9)]  // the ninth found no place
    public async Task AnEventThatIsGivenUp_IsLogged_ByIdsOnly(int events)
    {
        var subscriptions = WebhookPipeline.Subscriptions(1);
        var server = new HoldableServer();
        using var pipeline = new WebhookPipeline(Identity(subscriptions), server.Handler, new InstantClock());
        await Task.WhenAll(Publish(pipeline, 2));
        pipeline.Warnings.Clear();
        server.Hold();
        var burst = Publish(pipeline, events);
        await UntilAsync(() => server.Held + burst.Count(event_ => event_.IsCompleted) == events, "every event under way or done");

        server.Release(HttpStatusCode.BadGateway);
        await Task.WhenAll(burst);

        Assert.Equal(events, pipeline.Warnings.Count);
        Assert.All(pipeline.Warnings, warning =>
        {
            Assert.Contains(subscriptions[0].Id.ToString(), warning);
            Assert.Contains("order.updated", warning);
            Assert.DoesNotContain("8.8.8.8", warning);
        });
    }

    private static StubHandler Identity(int hooks) => Identity(WebhookPipeline.Subscriptions(hooks));

    private static StubHandler Identity(IReadOnlyList<WebhookSubscription> subscriptions) => new(_ => WebhookPipeline.Json(subscriptions
        .Select(hook => new { id = hook.Id, url = hook.Url, secret = hook.Secret, events = "order.updated,price.updated" })));

    /// <summary>Events of <see cref="Customer"/>, all at the same time.</summary>
    private static Task[] Publish(WebhookPipeline pipeline, int events, CancellationToken ct = default) =>
        Enumerable.Range(0, events)
            .Select(_ => Task.Run(() => pipeline.PublishAsync(WebhookPipeline.OrderUpdate(), Customer, ct), CancellationToken.None))
            .ToArray();

    /// <summary>A customer with one hook, on <paramref name="server"/>, that has just failed four times in a row.</summary>
    private static async Task<WebhookPipeline> WithAFailingHookAsync(HoldableServer server)
    {
        var pipeline = new WebhookPipeline(Identity(1), server.Handler, new InstantClock());
        await Task.WhenAll(Publish(pipeline, 2));
        return pipeline;
    }

    /// <summary>Waits less than the 4 seconds after which the client gives a held request up.</summary>
    private static async Task UntilAsync(Func<bool> condition, string what)
    {
        for (var waited = 0; waited < 300; waited++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(10);
        }

        Assert.Fail($"Not within 3 seconds: {what}");
    }

    /// <summary>A customer's server that can keep its callers waiting. It answers 502 until told otherwise.</summary>
    private sealed class HoldableServer
    {
        private TaskCompletionSource<HttpStatusCode>? _release;
        private int _requests;
        private int _held;

        public HttpStatusCode Answer { get; set; } = HttpStatusCode.BadGateway;

        /// <summary>All requests so far.</summary>
        public int Requests => Volatile.Read(ref _requests);

        /// <summary>The requests that came since <see cref="Hold"/>.</summary>
        public int Held => Volatile.Read(ref _held);

        public StubHandler Handler => new((_, ct) => AnswerAsync(ct));

        public void Hold() => _release = new TaskCompletionSource<HttpStatusCode>(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Answers everybody who waits, and later callers at once.</summary>
        public void Release(HttpStatusCode answer, HttpStatusCode? thenAnswer = null)
        {
            Answer = thenAnswer ?? answer;
            var waiting = _release!;
            _release = null;
            waiting.SetResult(answer);
        }

        public async Task<HttpResponseMessage> AnswerAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref _requests);
            if (_release is not { } release)
            {
                return WebhookPipeline.Status(Answer);
            }

            Interlocked.Increment(ref _held);
            return WebhookPipeline.Status(await release.Task.WaitAsync(ct));
        }
    }

    /// <summary>A clock whose timers fire at once and that remembers how long they should have taken.</summary>
    private sealed class InstantClock : TimeProvider
    {
        public ConcurrentQueue<TimeSpan> Delays { get; } = new();

        public override DateTimeOffset GetUtcNow() => new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Delays.Enqueue(dueTime);
            return System.CreateTimer(callback, state, TimeSpan.Zero, period);
        }
    }
}
