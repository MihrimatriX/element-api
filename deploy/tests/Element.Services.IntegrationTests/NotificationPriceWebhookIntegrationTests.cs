using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Element.Services.IntegrationTests.Infrastructure;
using Element.Services.Notification.API.Webhooks;
using Element.Shared.Events;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Element.Services.IntegrationTests;

/// <summary>
/// notification-service on real RabbitMQ (review finding 4): the catalogue's price events become one signed
/// "price.updated" delivery per subscriber, over every page of the subscription list. The identity service's
/// list and the customers' endpoints are played by HTTP handlers, because a webhook only goes to public HTTPS.
/// </summary>
[Trait("Category", "Integration")]
public class NotificationPriceWebhookIntegrationTests : IClassFixture<IntegrationTestContainers>
{
    private const int Subscribers = 130;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly IntegrationTestContainers _containers;

    public NotificationPriceWebhookIntegrationTests(IntegrationTestContainers containers)
    {
        _containers = containers;
    }

    [Fact]
    public async Task PriceEventsOnTheBroker_ReachEverySubscriberOnce_SignedAndWithTheLatestPrices_AndOldPricesReachNobody()
    {
        var subscriptions = Enumerable.Range(0, Subscribers)
            .Select(_ => Guid.NewGuid())
            .Order()
            .Select(id => new Subscription(id, $"https://hooks.example.test/{id:N}", $"secret-{id:N}"))
            .ToList();
        var listRequests = new ConcurrentQueue<string>();
        var deliveries = new ConcurrentQueue<Delivery>();

        var identity = new StubHandler(request =>
        {
            listRequests.Enqueue(request.RequestUri!.Query);
            var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
            var start = query["after"] is { } after ? subscriptions.FindIndex(subscription => subscription.Id == Guid.Parse(after)) + 1 : 0;
            var page = subscriptions.Skip(start).Take(int.Parse(query["limit"]!))
                .Select(subscription => new { id = subscription.Id, url = subscription.Url, secret = subscription.Secret, events = "price.updated" });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(page) });
        });
        var customers = new StubHandler(async request =>
        {
            deliveries.Enqueue(new Delivery(
                request.RequestUri!.ToString(),
                await request.Content!.ReadAsStringAsync(),
                request.Headers.GetValues("X-Element-Event").Single(),
                request.Headers.GetValues("X-Element-Signature").Single(),
                request.Headers.GetValues("X-Element-Delivery").Single()));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });

        await using var app = new WebApplicationFactory<WebhookFanout>().WithWebHostBuilder(builder =>
        {
            IntegrationTestSettings.RabbitMqSettings(_containers)(builder);
            builder.ConfigureTestServices(services =>
            {
                services.AddHttpClient(WebhookFanout.InternalClientName).ConfigurePrimaryHttpMessageHandler(() => identity);
                services.AddHttpClient(WebhookFanout.PublicClientName).ConfigurePrimaryHttpMessageHandler(() => customers);
            });
        });
        var client = app.CreateClient();
        await BrokerSpy.UntilAsync(async () => (await client.GetAsync("/health/ready")).IsSuccessStatusCode,
            Timeout, "notification /health/ready");

        // Prices from an hour ago, as they wait in the queue after an outage: consumed, announced to nobody.
        await PublishPricesAsync(DateTime.UtcNow.AddHours(-1), ("Au", 1m));
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.Empty(deliveries);
        Assert.Empty(listRequests);

        // A simulator tick and a sale right after it, the way the catalogue publishes them. Sent together, so
        // both are in the queue within the batch window whatever order they arrive in.
        var saleAt = DateTime.UtcNow;
        await Task.WhenAll(
            PublishPricesAsync(saleAt.AddMilliseconds(-300), ("Au", 75.10m), ("Fe", 0.40m), ("Ag", 0.95m)),
            PublishPricesAsync(saleAt, ("Au", 75.60m)));

        await BrokerSpy.UntilAsync(() => Task.FromResult(deliveries.Count >= Subscribers), Timeout, "a delivery to every subscriber");
        // Longer than the batch window: a second delivery for the sale would have arrived by now.
        await Task.Delay(TimeSpan.FromSeconds(3));

        // Every subscriber once: the two events were one delivery, read over two subscription pages.
        Assert.Equal(subscriptions.Select(subscription => subscription.Url).Order(), deliveries.Select(delivery => delivery.Url).Order());
        Assert.Equal(2, listRequests.Count);
        Assert.Contains($"after={subscriptions[WebhookFanout.BroadcastPageSize - 1].Id}", listRequests.Last());

        // One body for everyone: the latest price of each element that changed, under the names the docs promise.
        var body = Assert.Single(deliveries.Select(delivery => delivery.Body).Distinct());
        var payload = JsonDocument.Parse(body).RootElement;
        var prices = payload.GetProperty("Prices").EnumerateArray()
            .Select(price => (price.GetProperty("Symbol").GetString(), price.GetProperty("Price").GetDecimal()))
            .ToList();
        Assert.Equal([("Ag", 0.95m), ("Au", 75.60m), ("Fe", 0.40m)], prices);
        Assert.Equal(saleAt, payload.GetProperty("ChangedAt").GetDateTime().ToUniversalTime(), TimeSpan.FromMilliseconds(1));
        Assert.InRange(payload.GetProperty("Timestamp").GetInt64(),
            new DateTimeOffset(saleAt).ToUnixTimeSeconds(), DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        // Signed with each subscriber's own secret, named as the event, and one delivery id for the whole round.
        Assert.Single(deliveries.Select(delivery => delivery.DeliveryId).Distinct());
        Assert.All(deliveries, delivery =>
        {
            Assert.Equal("price.updated", delivery.Event);
            var secret = subscriptions.Single(subscription => subscription.Url == delivery.Url).Secret;
            var expected = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(delivery.Body)));
            Assert.Equal(expected.ToLowerInvariant(), delivery.Signature);
        });
    }

    private Task PublishPricesAsync(DateTime changedAt, params (string Symbol, decimal Price)[] prices) =>
        SagaEventPublisher.PublishAsync(_containers, nameof(ElementPricesChangedEvent), new
        {
            changedAt,
            prices = prices.Select(price => new { symbol = price.Symbol, price = price.Price }),
        });

    private sealed record Subscription(Guid Id, string Url, string Secret);

    private sealed record Delivery(string Url, string Body, string Event, string Signature, string DeliveryId);

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }
}
