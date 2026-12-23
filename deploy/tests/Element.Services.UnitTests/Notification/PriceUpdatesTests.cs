using System.Net;
using System.Text.Json;
using Element.Services.Notification.API.Consumers;
using Element.Services.Notification.API.Contracts;
using Element.Shared.Events;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Element.Services.UnitTests.Notification;

/// <summary>Price events become one "price.updated" body with the latest price per element.</summary>
public class PriceUpdatesTests
{
    private static readonly DateTime Tick = new(2026, 11, 30, 10, 0, 15, DateTimeKind.Utc);
    private static readonly DateTimeOffset JustAfterTheTick = new DateTimeOffset(Tick).AddSeconds(2);

    [Fact]
    public void Payload_HasTheLatestPriceOfEveryElement_WhateverOrderTheEventsArrivedIn()
    {
        var tick = new ElementPricesChangedEvent(Tick, [new("Fe", 0.40m), new("Au", 75.10m), new("Ag", 0.95m)]);
        var saleAfterTheTick = new ElementPricesChangedEvent(Tick.AddSeconds(1), [new("Au", 75.60m)]);
        var saleBeforeTheTick = new ElementPricesChangedEvent(Tick.AddSeconds(-3), [new("Fe", 0.39m)]);

        var payload = PriceUpdatedPayload.From([saleAfterTheTick, tick, saleBeforeTheTick], JustAfterTheTick);

        Assert.NotNull(payload);
        Assert.Equal(Tick.AddSeconds(1), payload.ChangedAt);
        Assert.Equal([new("Ag", 0.95m), new("Au", 75.60m), new("Fe", 0.40m)], payload.Prices);
        Assert.Equal(JustAfterTheTick.ToUnixTimeSeconds(), payload.Timestamp);
    }

    [Fact]
    public void Payload_IsSentWithTheseNames()
    {
        var payload = PriceUpdatedPayload.From([new ElementPricesChangedEvent(Tick, [new("Au", 75.6m)])], JustAfterTheTick);

        Assert.Equal(
            """{"ChangedAt":"2026-11-30T10:00:15Z","Prices":[{"Symbol":"Au","Price":75.6}],"Timestamp":1796032817}""",
            JsonSerializer.Serialize((object)payload!));
    }

    [Fact]
    public void Payload_IsNothing_ForPricesThatAreTooOld_OrNoPriceAtAll()
    {
        var old = new ElementPricesChangedEvent(Tick, [new("Au", 75.6m)]);
        var stillFresh = new DateTimeOffset(Tick) + PriceUpdatedPayload.StaleAfter;

        Assert.NotNull(PriceUpdatedPayload.From([old], stillFresh));
        Assert.Null(PriceUpdatedPayload.From([old], stillFresh.AddSeconds(1)));
        Assert.Null(PriceUpdatedPayload.From([], JustAfterTheTick));
        Assert.Null(PriceUpdatedPayload.From([new ElementPricesChangedEvent(Tick, [])], JustAfterTheTick));
    }

    [Fact]
    public async Task Consumer_DeliversEventsThatArriveTogetherAsOneWebhook_AndNothingForOldPrices()
    {
        var bodies = new List<string>();
        var headers = new List<(string Event, string Delivery)>();
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var webhooks = new WebhookPipeline(
            new StubHandler(new PagedIdentity(WebhookPipeline.Subscriptions(1)).Handle),
            new StubHandler(async (request, ct) =>
            {
                var body = await request.Content!.ReadAsStringAsync(ct);
                lock (bodies)
                {
                    bodies.Add(body);
                    headers.Add((request.Headers.GetValues("X-Element-Event").Single(), request.Headers.GetValues("X-Element-Delivery").Single()));
                }

                delivered.TrySetResult();
                return WebhookPipeline.Status(HttpStatusCode.NoContent);
            }));

        var provider = new ServiceCollection()
            .AddSingleton(webhooks.Broadcast)
            .AddSingleton(TimeProvider.System)
            .AddLogging()
            .AddMassTransitTestHarness(bus =>
            {
                bus.AddConsumer<PriceUpdatesConsumer>(consumer => consumer.Options<BatchOptions>(batch => batch
                    .SetMessageLimit(PriceUpdatesConsumer.BatchMessageLimit)
                    .SetTimeLimit(PriceUpdatesConsumer.BatchTimeLimit)
                    .SetConcurrencyLimit(1)));
                // A wait ends at once when its message is seen; the short default gives up too soon on a busy build machine.
                bus.SetTestTimeouts(testTimeout: WebhookPipeline.Limit, testInactivityTimeout: WebhookPipeline.Limit);
            })
            .BuildServiceProvider(true);
        await using var stop = new LimitedStop(provider);
        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start().WaitAsync(WebhookPipeline.Limit);

        // Prices from an hour ago (the queue after an outage): consumed, not announced.
        await harness.Bus.Publish(new ElementPricesChangedEvent(DateTime.UtcNow.AddHours(-1), [new("Au", 1m)]));
        Assert.True(await harness.Consumed.Any<ElementPricesChangedEvent>().WaitAsync(WebhookPipeline.Limit));
        await Task.Delay(PriceUpdatesConsumer.BatchTimeLimit * 2);
        Assert.Empty(bodies);

        // A tick and a sale right after it.
        var now = DateTime.UtcNow;
        var saleId = Guid.NewGuid();
        await harness.Bus.Publish(new ElementPricesChangedEvent(now.AddMilliseconds(-200), [new("Au", 75.1m), new("Fe", 0.4m)]));
        await harness.Bus.Publish(new ElementPricesChangedEvent(now, [new("Au", 75.6m)]), context => context.MessageId = saleId);
        await delivered.Task.WaitAsync(WebhookPipeline.Limit);
        await Task.Delay(PriceUpdatesConsumer.BatchTimeLimit * 2);

        var body = JsonDocument.Parse(Assert.Single(bodies)).RootElement;
        // Named after the newest event, so the same batch handed over again carries the same id.
        Assert.Equal([("price.updated", saleId.ToString())], headers);
        var prices = body.GetProperty("Prices").EnumerateArray()
            .ToDictionary(price => price.GetProperty("Symbol").GetString()!, price => price.GetProperty("Price").GetDecimal());
        Assert.Equal(new Dictionary<string, decimal> { ["Au"] = 75.6m, ["Fe"] = 0.4m }, prices);
    }

    [Fact]
    public async Task Consumer_CutOffByAShutdown_Throws_SoTheBrokerKeepsThePrices()
    {
        using var stopping = new CancellationTokenSource();
        using var webhooks = new WebhookPipeline(
            new StubHandler(new PagedIdentity(WebhookPipeline.Subscriptions(1)).Handle),
            new StubHandler(async (_, ct) =>
            {
                await stopping.CancelAsync();
                ct.ThrowIfCancellationRequested();
                return WebhookPipeline.Status(HttpStatusCode.NoContent);
            }));
        var price = Mock.Of<ConsumeContext<ElementPricesChangedEvent>>(context =>
            context.Message == new ElementPricesChangedEvent(DateTime.UtcNow, new List<ElementPriceItem> { new("Au", 75.6m) }));
        var batch = new Mock<Batch<ElementPricesChangedEvent>>();
        batch.Setup(prices => prices.GetEnumerator()).Returns(() => new[] { price }.AsEnumerable().GetEnumerator());
        var delivery = Mock.Of<ConsumeContext<Batch<ElementPricesChangedEvent>>>(context =>
            context.Message == batch.Object && context.CancellationToken == stopping.Token);
        var consumer = new PriceUpdatesConsumer(webhooks.Broadcast, TimeProvider.System, NullLogger<PriceUpdatesConsumer>.Instance);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => consumer.Consume(delivery).WaitAsync(WebhookPipeline.Limit));
    }
}
