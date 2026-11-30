using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Element.Services.Notification.API.Consumers;
using Element.Services.Notification.API.Webhooks;
using Element.Shared.Events;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.Configuration;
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
        var eventNames = new List<string>();
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(WebhookFanout.InternalClientName)).Returns(() => new HttpClient(new StubHandler(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new[] { new { id = Guid.NewGuid(), url = "https://8.8.8.8/hook", secret = "s", events = "price.updated" } }),
            }))));
        factory.Setup(f => f.CreateClient(WebhookFanout.PublicClientName)).Returns(() => new HttpClient(new StubHandler(async request =>
        {
            var body = await request.Content!.ReadAsStringAsync();
            lock (bodies)
            {
                bodies.Add(body);
                eventNames.Add(request.Headers.GetValues("X-Element-Event").Single());
            }

            delivered.TrySetResult();
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        })));

        await using var provider = new ServiceCollection()
            .AddSingleton(new WebhookFanout(factory.Object, new ConfigurationBuilder().Build(), NullLogger<WebhookFanout>.Instance))
            .AddSingleton(TimeProvider.System)
            .AddLogging()
            .AddMassTransitTestHarness(bus => bus.AddConsumer<PriceUpdatesConsumer>(consumer => consumer.Options<BatchOptions>(batch => batch
                .SetMessageLimit(PriceUpdatesConsumer.BatchMessageLimit)
                .SetTimeLimit(PriceUpdatesConsumer.BatchTimeLimit)
                .SetConcurrencyLimit(1))))
            .BuildServiceProvider(true);
        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        // Prices from an hour ago (the queue after an outage): consumed, not announced.
        await harness.Bus.Publish(new ElementPricesChangedEvent(DateTime.UtcNow.AddHours(-1), [new("Au", 1m)]));
        Assert.True(await harness.Consumed.Any<ElementPricesChangedEvent>());
        await Task.Delay(PriceUpdatesConsumer.BatchTimeLimit * 2);
        Assert.Empty(bodies);

        // A tick and a sale right after it.
        var now = DateTime.UtcNow;
        await harness.Bus.Publish(new ElementPricesChangedEvent(now.AddMilliseconds(-200), [new("Au", 75.1m), new("Fe", 0.4m)]));
        await harness.Bus.Publish(new ElementPricesChangedEvent(now, [new("Au", 75.6m)]));
        await delivered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(PriceUpdatesConsumer.BatchTimeLimit * 2);

        var body = JsonDocument.Parse(Assert.Single(bodies)).RootElement;
        Assert.Equal(["price.updated"], eventNames);
        var prices = body.GetProperty("Prices").EnumerateArray()
            .ToDictionary(price => price.GetProperty("Symbol").GetString()!, price => price.GetProperty("Price").GetDecimal());
        Assert.Equal(new Dictionary<string, decimal> { ["Au"] = 75.6m, ["Fe"] = 0.4m }, prices);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }
}
