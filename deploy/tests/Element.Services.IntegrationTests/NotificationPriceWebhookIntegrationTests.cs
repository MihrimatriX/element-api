using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Element.Services.IntegrationTests.Infrastructure;
using Element.Services.Notification.API.Application;
using Element.Services.Notification.API.Consumers;
using Element.Services.Notification.API.Infrastructure;
using Element.Shared.Events;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace Element.Services.IntegrationTests;

/// <summary>
/// notification-service on real RabbitMQ (review finding 4): the catalogue's price events become one signed
/// "price.updated" delivery per subscriber, over every page of the subscription list. The identity service's
/// list and the customers' endpoints are played by HTTP handlers, because a webhook only goes to public HTTPS.
/// </summary>
[Trait("Category", "Integration")]
public class NotificationPriceWebhookIntegrationTests : IClassFixture<IntegrationTestContainers>, IAsyncLifetime
{
    private const int Subscribers = 130;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly IntegrationTestContainers _containers;

    public NotificationPriceWebhookIntegrationTests(IntegrationTestContainers containers)
    {
        _containers = containers;
    }

    /// <summary>The tests share one broker: what an earlier one left in the queues must not reach the next one's service.</summary>
    public async Task InitializeAsync()
    {
        await using var connection = await ConnectAsync();
        await using var channel = await connection.CreateChannelAsync();
        foreach (var queue in new[] { UpdateOrderStatusConsumer.QueueName, UpdateOrderStatusConsumer.QueueName + "_error", PriceUpdatesConsumer.QueueName })
        {
            await channel.QueueDeleteAsync(queue); // the service declares its queues when it starts
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;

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

        await using var app = await StartNotificationAsync(identity, customers);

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
        Assert.Contains($"after={subscriptions[BroadcastFanout.PageSize - 1].Id}", listRequests.Last());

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

    [Theory]
    [InlineData(false)] // between the two attempts at a hook that failed
    [InlineData(true)]  // between the broker retries, because identity-service was already down
    public async Task OrderUpdate_CutOffByAShutdown_IsDeliveredByTheNextInstance_UnderTheSameId(bool identityIsDown)
    {
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failing = new StubHandler(_ =>
        {
            waiting.TrySetResult();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
        });
        var messageId = Guid.NewGuid();
        var stopping = new Stopwatch();

        await using (var first = await StartNotificationAsync(identityIsDown ? failing : OneHookPerCustomer(), failing))
        {
            await BrokerSpy.PublishAsync(_containers, nameof(UpdateOrderStatusEvent),
                new { orderId = Guid.NewGuid(), status = "Shipping", customerId = Guid.NewGuid() }, messageId);
            await waiting.Task.WaitAsync(Timeout);
            stopping.Start();
        }

        // The consumer is told to give up after 5 s. Docker kills the container after 10.
        Assert.InRange(stopping.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(7.5));

        var delivered = new ConcurrentQueue<string>();
        var working = new StubHandler(request =>
        {
            delivered.Enqueue(request.Headers.GetValues("X-Element-Delivery").Single());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        });
        await using var second = await StartNotificationAsync(OneHookPerCustomer(), working);

        await BrokerSpy.UntilAsync(() => Task.FromResult(!delivered.IsEmpty), Timeout, "the update delivered by the next instance");
        Assert.Equal([messageId.ToString()], delivered);
        Assert.Equal(0u, await WaitingInAsync(UpdateOrderStatusConsumer.QueueName + "_error"));
    }

    [Fact]
    public async Task EventsThatWaitedForAnUpgrade_AreTakenFromTheQueuesTheyWaitIn()
    {
        // The names, and the arguments, in the broker of every installation.
        var queues = new Dictionary<string, (string Event, Dictionary<string, object?> Arguments)>
        {
            ["notification-order-updates"] = (nameof(UpdateOrderStatusEvent), []),
            ["notification-price-updates"] = (nameof(ElementPricesChangedEvent), new() { ["x-message-ttl"] = 60_000 }),
        };
        await using (var connection = await ConnectAsync())
        await using (var channel = await connection.CreateChannelAsync())
        {
            foreach (var (queue, (name, arguments)) in queues)
            {
                await channel.ExchangeDeclareAsync("Element.Shared.Events:" + name, ExchangeType.Fanout, durable: true);
                await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, arguments);
                await channel.QueueBindAsync(queue, "Element.Shared.Events:" + name, string.Empty);
            }

            await PublishStatusAsync(Guid.NewGuid());
            await PublishPricesAsync(DateTime.UtcNow, ("Au", 75m));
            foreach (var (queue, (name, _)) in queues)
            {
                await BrokerSpy.UntilAsync(async () => await WaitingInAsync(queue) == 1, Timeout, $"a message waiting in {queue}");
                // A service that listens elsewhere must not get it through the exchange either.
                await channel.QueueUnbindAsync(queue, "Element.Shared.Events:" + name, string.Empty);
            }
        }

        var delivered = new ConcurrentQueue<string>();
        await using var app = await StartNotificationAsync(
            new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new[] { new { id = Guid.NewGuid(), url = "https://hooks.example.test/", secret = "s" } }),
            })),
            new StubHandler(request =>
            {
                delivered.Enqueue(request.Headers.GetValues("X-Element-Event").Single());
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }));

        await BrokerSpy.UntilAsync(() => Task.FromResult(delivered.Count >= 2), Timeout, "both waiting events delivered");
        Assert.Equal(["order.updated", "price.updated"], delivered.Order());
    }

    [Fact]
    public async Task OneCustomersDeadEndpoint_DoesNotHoldBackAnotherCustomersUpdate()
    {
        var unlucky = Guid.NewGuid();
        var other = Guid.NewGuid();
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var customers = new StubHandler(async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath.Contains(unlucky.ToString("N"), StringComparison.Ordinal))
            {
                await Task.Delay(System.Threading.Timeout.Infinite, ct); // ends with the client's own timeout
            }

            arrived.TrySetResult();
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        await using var app = await StartNotificationAsync(OneHookPerCustomer(), customers);

        // Several times more updates than the service works on at once. Each would be busy for 18 seconds (4 + 10 + 4)
        // if every one of them waited for the dead endpoint, and the other customer's update for all of them.
        await Task.WhenAll(Enumerable.Range(0, UpdateOrderStatusConsumer.ConcurrentEvents * 5).Select(_ => PublishStatusAsync(unlucky)));
        await PublishStatusAsync(other);

        // One attempt's timeout, until the endpoint is known to be dead, and some time to spare.
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(12));
    }

    [Fact]
    public async Task AnIdentityServiceThatHangs_DelaysAnOrderUpdate_ButDoesNotLoseIt()
    {
        var reads = 0;
        var messageId = Guid.NewGuid();
        var delivered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var list = OneHookPerCustomer();
        var identity = new StubHandler(async (request, ct) =>
        {
            if (Interlocked.Increment(ref reads) == 1)
            {
                await Task.Delay(System.Threading.Timeout.Infinite, ct); // ends with the client's own timeout
            }

            return await list.AnswerAsync(request, ct);
        });
        await using var app = await StartNotificationAsync(identity, new StubHandler(request =>
        {
            delivered.TrySetResult(request.Headers.GetValues("X-Element-Delivery").Single());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        }));

        await BrokerSpy.PublishAsync(_containers, nameof(UpdateOrderStatusEvent),
            new { orderId = Guid.NewGuid(), status = "Shipping", customerId = Guid.NewGuid() }, messageId);

        // The read is given up after 4 seconds and the event tried again 5 seconds later.
        Assert.Equal(messageId.ToString(), await delivered.Task.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Equal(2, reads);
    }

    private Task PublishStatusAsync(Guid customerId) =>
        BrokerSpy.PublishAsync(_containers, nameof(UpdateOrderStatusEvent),
            new { orderId = Guid.NewGuid(), status = "Completed", customerId }, Guid.NewGuid());

    /// <summary>An identity service where every customer has one hook, with the customer's id in its path.</summary>
    private static StubHandler OneHookPerCustomer() => new(request =>
    {
        var customer = Guid.Parse(HttpUtility.ParseQueryString(request.RequestUri!.Query)["customerId"]!);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new[] { new { id = customer, url = $"https://hooks.example.test/{customer:N}", secret = "s", events = "order.updated" } }),
        });
    });

    private async Task<WebApplicationFactory<UpdateOrderStatusConsumer>> StartNotificationAsync(HttpMessageHandler identity, HttpMessageHandler customers)
    {
        var app = new WebApplicationFactory<UpdateOrderStatusConsumer>().WithWebHostBuilder(builder =>
        {
            IntegrationTestSettings.RabbitMqSettings(_containers)(builder);
            builder.ConfigureTestServices(services =>
            {
                services.AddHttpClient(IdentitySubscriptionDirectory.ClientName).ConfigurePrimaryHttpMessageHandler(() => identity);
                services.AddHttpClient(HttpWebhookSender.ClientName).ConfigurePrimaryHttpMessageHandler(() => customers);
            });
        });
        var client = app.CreateClient();
        await BrokerSpy.UntilAsync(async () => (await client.GetAsync("/health/ready")).IsSuccessStatusCode,
            Timeout, "notification /health/ready");
        return app;
    }

    /// <summary>Messages waiting in a queue; none when the queue was never needed.</summary>
    private async Task<uint> WaitingInAsync(string queue)
    {
        await using var connection = await ConnectAsync();
        await using var channel = await connection.CreateChannelAsync();
        try
        {
            return (await channel.QueueDeclarePassiveAsync(queue)).MessageCount;
        }
        catch (OperationInterruptedException)
        {
            return 0;
        }
    }

    private Task<IConnection> ConnectAsync() =>
        new ConnectionFactory { HostName = _containers.RabbitHost, Port = _containers.RabbitPort }.CreateConnectionAsync();

    private Task PublishPricesAsync(DateTime changedAt, params (string Symbol, decimal Price)[] prices) =>
        SagaEventPublisher.PublishAsync(_containers, nameof(ElementPricesChangedEvent), new
        {
            changedAt,
            prices = prices.Select(price => new { symbol = price.Symbol, price = price.Price }),
        });

    private sealed record Subscription(Guid Id, string Url, string Secret);

    private sealed record Delivery(string Url, string Body, string Event, string Signature, string DeliveryId);

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send)
            : this((request, _) => send(request))
        {
        }

        public Task<HttpResponseMessage> AnswerAsync(HttpRequestMessage request, CancellationToken ct) => send(request, ct);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
