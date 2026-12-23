using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Element.Services.IntegrationTests.Infrastructure;
using Element.Shared.Events;
using Npgsql;

namespace Element.Services.IntegrationTests;

/// <summary>
/// The real Node order-service process on Testcontainers: order ownership, auth guard, health, cancellation,
/// account deletion, a message nobody can use and lost connections. Rules, races and the HTTP contract in full are covered by the
/// service's own tests (order-service, npm test); here the point is the built process and the real broker.
/// Wallet behaviour lives in wallet-service and is covered by <see cref="WalletServiceIntegrationTests"/>.
/// </summary>
[Trait("Category", "Integration")]
public class OrderServiceIntegrationTests : IClassFixture<IntegrationTestContainers>
{
    /// <summary>Nothing listens here; these tests never need catalog prices.</summary>
    private const string UnreachableCatalogUrl = "http://127.0.0.1:59999";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IntegrationTestContainers _containers;

    public OrderServiceIntegrationTests(IntegrationTestContainers containers)
    {
        _containers = containers;
    }

    [Fact]
    public async Task GetUserOrders_ReturnsEmptyList_WhenNoOrders()
    {
        await using var host = new OrderNodeTestHost();
        await host.StartAsync(_containers, UnreachableCatalogUrl);

        var client = host.CreateClient();
        client.DefaultRequestHeaders.Add("X-User-Id", Guid.NewGuid().ToString());

        var response = await client.GetAsync("/api/v1/orders");

        response.EnsureSuccessStatusCode();
        var orders = await response.Content.ReadFromJsonAsync<OrderApiResponse[]>(JsonOptions);
        Assert.NotNull(orders);
        Assert.Empty(orders);
    }

    [Fact]
    public async Task PostOrder_WithoutUser_Returns401()
    {
        await using var host = new OrderNodeTestHost();
        await host.StartAsync(_containers, UnreachableCatalogUrl);
        var client = host.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/orders", new { elementSymbol = "Au", quantity = 1 });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetOrder_WrongUser_Returns404()
    {
        await using var host = new OrderNodeTestHost();
        await host.StartAsync(_containers, UnreachableCatalogUrl);
        var owner = Guid.NewGuid();
        var other = Guid.NewGuid().ToString();
        var orderId = Guid.NewGuid();
        await InsertOrderAsync(orderId, owner, "Submitted");

        // Another user must not even learn that the order exists.
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Add("X-User-Id", other);
        var stolen = await client.GetAsync($"/api/v1/orders/{orderId}");
        Assert.Equal(HttpStatusCode.NotFound, stolen.StatusCode);

        client.DefaultRequestHeaders.Remove("X-User-Id");
        client.DefaultRequestHeaders.Add("X-User-Id", owner.ToString());
        var own = await client.GetAsync($"/api/v1/orders/{orderId}");
        own.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Health_ReturnsHealthy_WhenDependenciesUp()
    {
        await using var host = new OrderNodeTestHost();
        await host.StartAsync(_containers, UnreachableCatalogUrl);

        var client = host.CreateClient();
        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var health = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Healthy", health.GetProperty("status").GetString());
        var checks = health.GetProperty("checks").EnumerateArray().ToDictionary(
            check => check.GetProperty("name").GetString()!,
            check => check.GetProperty("ok").GetBoolean());
        Assert.Equal(new Dictionary<string, bool> { ["PostgreSQL"] = true, ["RabbitMQ"] = true }, checks);
    }

    [Fact]
    public async Task PostOrder_WhileTheCatalogueIsAway_Returns503WithRetryAfter_AndStoresNothing()
    {
        await using var host = new OrderNodeTestHost();
        await host.StartAsync(_containers, UnreachableCatalogUrl);
        var customer = Guid.NewGuid();
        using var client = ClientOf(host, customer);

        var response = await client.PostAsJsonAsync("/api/v1/orders", new { elementSymbol = "Au", quantity = 1 });

        await ProblemAssert.IsProblemWithLegacyMemberAsync(response, HttpStatusCode.ServiceUnavailable, "error");
        Assert.Equal(TimeSpan.FromSeconds(5), response.Headers.RetryAfter?.Delta);
        Assert.Empty(await OrdersOfAsync(host, customer));
    }

    [Fact]
    public async Task LostConnections_AreOpenedAgain_InTheSameProcess()
    {
        await using var host = new OrderNodeTestHost();
        await host.StartAsync(_containers, UnreachableCatalogUrl);
        var customer = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        await InsertOrderAsync(orderId, customer, "Submitted", inFlight: true);
        using var client = host.CreateClient();

        await CutConnectionsAsync();

        // The service pauses before it connects to RabbitMQ again, so the loss can be seen from outside.
        await BrokerSpy.UntilAsync(
            async () => (await client.GetAsync("/health/ready")).StatusCode == HttpStatusCode.ServiceUnavailable,
            TimeSpan.FromSeconds(10), "the lost connection in the health report");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        await BrokerSpy.UntilAsync(
            async () => (await client.GetAsync("/health/ready")).StatusCode == HttpStatusCode.OK,
            TimeSpan.FromSeconds(30), "the connections back");

        // Consumes on the new channel, writes on a new database connection.
        await SagaEventPublisher.PublishStockReservedAsync(_containers, orderId);
        await BrokerSpy.UntilAsync(
            async () => (await OrdersOfAsync(host, customer)).Single().Status == "StockReserved",
            TimeSpan.FromSeconds(30), "a saga message handled after the loss");
        Assert.True(host.IsRunning);
    }

    /// <summary>
    /// A broker that falls silent sends no goodbye; only missed heartbeats tell, and it takes two of them. With
    /// RabbitMQ's own 60 s that is longer than the 120 s an order may wait for an answer.
    /// </summary>
    [Fact]
    public async Task SilentBroker_IsNoticedLongBeforeAWaitingOrderTimesOut()
    {
        await using var host = new OrderNodeTestHost();
        await host.StartAsync(_containers, UnreachableCatalogUrl);

        var connections = await _containers.RabbitMq.ExecAsync(
            ["rabbitmqctl", "-q", "list_connections", "timeout", "client_properties"]);

        var ofTheService = Assert.Single(connections.Stdout.Split('\n'), line => line.Contains("amqplib"));
        Assert.Equal("10", ofTheService.Split('\t')[0]);
    }

    [Fact]
    public async Task UnusableMessage_IsParkedForAPerson_AndTheNextOneIsStillHandled()
    {
        await using var host = new OrderNodeTestHost();
        await host.StartAsync(_containers, UnreachableCatalogUrl);
        var customer = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        await InsertOrderAsync(orderId, customer, "Submitted", inFlight: true);

        await SagaEventPublisher.PublishAsync(_containers, nameof(StockReservedEvent), new { note = "no order id" });
        await SagaEventPublisher.PublishStockReservedAsync(_containers, orderId);

        await BrokerSpy.UntilAsync(
            async () => (await OrdersOfAsync(host, customer)).Single().Status == "StockReserved",
            TimeSpan.FromSeconds(30), "the usable message handled");
        string? parked = null;
        await BrokerSpy.UntilAsync(async () =>
        {
            parked = await SagaEventPublisher.TakeFromQueueAsync(_containers, "order-service-saga_failed");
            return parked is not null;
        }, TimeSpan.FromSeconds(30), "the unusable message in the failed queue");
        Assert.Contains("no order id", parked);
    }

    [Fact]
    public async Task Cancel_StopsAnOrderBeforeShipment_CompensatesOnce_AndOnlyForItsOwner()
    {
        await using var host = new OrderNodeTestHost();
        await host.StartAsync(_containers, UnreachableCatalogUrl);
        var customer = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        await InsertOrderAsync(orderId, customer, "StockReserved", inFlight: true);
        await using var releases = await BrokerSpy.ListenAsync(_containers, nameof(OrderStockReleaseEvent));
        await using var refunds = await BrokerSpy.ListenAsync(_containers, nameof(PaymentRefundRequestedEvent));

        // Somebody else's order looks exactly like one that does not exist.
        using var stranger = ClientOf(host, Guid.NewGuid());
        await ProblemAssert.IsProblemAsync(await stranger.PostAsync(CancelPath(orderId), null), HttpStatusCode.NotFound);
        Assert.Equal("StockReserved", Assert.Single(await OrdersOfAsync(host, customer)).Status);

        using var client = ClientOf(host, customer);
        var first = await client.PostAsync(CancelPath(orderId), null);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("Failed", (await first.Content.ReadFromJsonAsync<OrderApiResponse>(JsonOptions))!.Status);

        // A second click, or a client that retries after a lost answer, gets the same answer and no second refund.
        var repeat = await client.PostAsync(CancelPath(orderId), null);
        Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
        Assert.Equal("Failed", (await repeat.Content.ReadFromJsonAsync<OrderApiResponse>(JsonOptions))!.Status);

        var released = 0;
        var refundAsked = 0;
        await BrokerSpy.UntilAsync(async () =>
        {
            released += CountFor(await releases.DrainAsync(), orderId);
            refundAsked += CountFor(await refunds.DrainAsync(), orderId);
            return released > 0 && refundAsked > 0;
        }, TimeSpan.FromSeconds(30), "the stock release and the refund request of the cancelled order on the bus");
        // Both requests are committed by now, so the outbox rows are final: one of each for the two requests.
        Assert.Equal(1, await CountOutboxAsync(orderId, nameof(OrderStockReleaseEvent)));
        Assert.Equal(1, await CountOutboxAsync(orderId, nameof(PaymentRefundRequestedEvent)));
    }

    [Theory]
    [InlineData("Shipping")]
    [InlineData("Completed")]
    public async Task Cancel_IsRefused_OnceTheOrderIsOnItsWay(string status)
    {
        await using var host = new OrderNodeTestHost();
        await host.StartAsync(_containers, UnreachableCatalogUrl);
        var customer = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        await InsertOrderAsync(orderId, customer, status, inFlight: true);

        using var client = ClientOf(host, customer);
        var response = await client.PostAsync(CancelPath(orderId), null);

        var problem = await ProblemAssert.IsProblemWithLegacyMemberAsync(response, HttpStatusCode.Conflict, "error");
        Assert.Equal("ORDER_NOT_CANCELLABLE", problem.GetProperty("reason").GetString());
        Assert.Equal(status, problem.GetProperty("orderStatus").GetString());
        Assert.Equal(status, Assert.Single(await OrdersOfAsync(host, customer)).Status);
        Assert.Equal(0, await CountOutboxAsync(orderId, nameof(OrderStockReleaseEvent)));
        Assert.Equal(0, await CountOutboxAsync(orderId, nameof(PaymentRefundRequestedEvent)));
    }

    [Fact]
    public async Task DeletedAccount_HasItsOrderInFlightStopped_AndLosesEveryOrderTenMinutesLater()
    {
        await using var host = new OrderNodeTestHost();
        await host.StartAsync(_containers, UnreachableCatalogUrl);
        var deleted = Guid.NewGuid();
        var other = Guid.NewGuid();
        var inFlight = Guid.NewGuid();
        var othersInFlight = Guid.NewGuid();
        await InsertOrderAsync(Guid.NewGuid(), deleted, "Completed");
        await InsertOrderAsync(Guid.NewGuid(), deleted, "Failed");
        await InsertOrderAsync(inFlight, deleted, "Shipping", inFlight: true);
        await InsertOrderAsync(Guid.NewGuid(), other, "Completed");
        await InsertOrderAsync(othersInFlight, other, "Shipping", inFlight: true);

        // identity-service announces a deletion twice; the test plays its part. After an outage of order-service
        // both announcements come back to back, so the second one cannot be what the erasure waits for.
        for (var announcement = 1; announcement <= 2; announcement++)
        {
            await SagaEventPublisher.PublishAsync(_containers, nameof(UserDeletedEvent), new UserDeletedEvent(deleted, DateTime.UtcNow));
        }

        // A customer cannot cancel in Shipping. A deleted account's order is stopped there too, because nobody is
        // left to receive the grams. Every order stays for the saga replies that may still be on their way.
        await BrokerSpy.UntilAsync(
            async () => (await OrdersOfAsync(host, deleted)).Single(order => order.Id == inFlight).Status == "Failed",
            TimeSpan.FromSeconds(30), "the order in flight of the deleted account stopped");
        Assert.Equal(3, (await OrdersOfAsync(host, deleted)).Length);
        Assert.Equal(1, await CountOutboxAsync(inFlight, nameof(OrderStockReleaseEvent)));
        Assert.Equal(1, await CountOutboxAsync(inFlight, nameof(PaymentRefundRequestedEvent)));

        await PassElevenMinutesAsync(deleted);
        await BrokerSpy.UntilAsync(
            async () => (await OrdersOfAsync(host, deleted)).Length == 0,
            TimeSpan.FromSeconds(30), "every order of the deleted account erased");
        Assert.Equal(0, await CountOutboxAsync(inFlight, nameof(OrderStockReleaseEvent)));

        var othersOrders = await OrdersOfAsync(host, other);
        Assert.Equal(2, othersOrders.Length);
        Assert.Equal("Shipping", othersOrders.Single(order => order.Id == othersInFlight).Status);
    }

    private static string CancelPath(Guid orderId) => $"/api/v1/orders/{orderId}/cancel";

    /// <summary>A client that calls the service as <paramref name="customerId"/>, the way the gateway does.</summary>
    private static HttpClient ClientOf(OrderNodeTestHost host, Guid customerId)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Add("X-User-Id", customerId.ToString());
        return client;
    }

    private static async Task<OrderApiResponse[]> OrdersOfAsync(OrderNodeTestHost host, Guid customerId)
    {
        using var client = ClientOf(host, customerId);
        return await client.GetFromJsonAsync<OrderApiResponse[]>("/api/v1/orders", JsonOptions) ?? [];
    }

    /// <summary>
    /// Ends every connection to order-service's database and to RabbitMQ from the server's side. The containers
    /// themselves keep running, because a restarted one would get another port on this machine.
    /// </summary>
    private async Task CutConnectionsAsync()
    {
        await using var connection = await OpenOrderDbAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid()";
        await command.ExecuteNonQueryAsync();
        var closed = await _containers.RabbitMq.ExecAsync(["rabbitmqctl", "close_all_connections", "cut by a test"]);
        Assert.Equal(0, closed.ExitCode);
    }

    /// <summary>How many of the captured envelopes carry a message about <paramref name="orderId"/>.</summary>
    private static int CountFor(IEnumerable<JsonElement> envelopes, Guid orderId) =>
        envelopes.Count(envelope =>
            envelope.GetProperty("message").TryGetProperty("orderId", out var id)
            && id.GetString() == orderId.ToString());

    /// <summary>
    /// Writes a 1 g gold order (total 10) straight into element_order_db, bypassing the API. An order
    /// <paramref name="inFlight"/> also gets the saga row every real order has; without one the service
    /// treats the order as long settled.
    /// </summary>
    private async Task InsertOrderAsync(Guid orderId, Guid customerId, string status, bool inFlight = false)
    {
        await using var connection = await OpenOrderDbAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            @"INSERT INTO orders (id, customer_id, element_symbol, quantity, total_price, status)
              VALUES (@id, @cid, 'AU', 1, 10, @status)";
        if (inFlight)
        {
            // No deadline: the timeout sweeper must not end the order while the test looks at it.
            command.CommandText +=
                @"; INSERT INTO saga_state (order_id, customer_id, element_symbol, quantity, total_price, current_state)
                    VALUES (@id, @cid, 'AU', 1, 10, @status)";
        }

        command.Parameters.AddWithValue("id", orderId);
        command.Parameters.AddWithValue("cid", customerId);
        command.Parameters.AddWithValue("status", status);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Moves everything order-service remembers about the end of the account's orders 11 minutes back.</summary>
    private async Task PassElevenMinutesAsync(Guid customerId)
    {
        await using var connection = await OpenOrderDbAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            @"UPDATE saga_state SET updated_at = updated_at - INTERVAL '11 minutes' WHERE customer_id = @cid;
              UPDATE deleted_customers SET announced_at = announced_at - INTERVAL '11 minutes' WHERE customer_id = @cid";
        command.Parameters.AddWithValue("cid", customerId);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Outbox rows of one event type that name <paramref name="orderId"/>, published or not.</summary>
    private async Task<long> CountOutboxAsync(Guid orderId, string messageType)
    {
        await using var connection = await OpenOrderDbAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM outbox_messages WHERE message_type = @type AND payload->>'orderId' = @id";
        command.Parameters.AddWithValue("type", messageType);
        command.Parameters.AddWithValue("id", orderId.ToString());
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private async Task<NpgsqlConnection> OpenOrderDbAsync()
    {
        var connection = new NpgsqlConnection(
            IntegrationTestSettings.BuildPostgresConnection(_containers, "element_order_db"));
        await connection.OpenAsync();
        return connection;
    }
}
