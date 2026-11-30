using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Element.Services.IntegrationTests.Infrastructure;
using Element.Shared.Events;
using Npgsql;

namespace Element.Services.IntegrationTests;

/// <summary>
/// The real Node order-service process on Testcontainers: order ownership, auth guard, health, cancellation
/// and account deletion.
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
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.IsSuccessStatusCode || body.Contains("Healthy", StringComparison.OrdinalIgnoreCase),
            $"Unexpected health response: {(int)response.StatusCode} {body}");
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
    public async Task DeletedAccount_LosesItsFinishedOrders_AndAnOrderInFlightIsStoppedFirst()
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

        // identity-service announces the deletion on the bus; the test plays its part.
        await SagaEventPublisher.PublishAsync(_containers, nameof(UserDeletedEvent), new UserDeletedEvent(deleted, DateTime.UtcNow));

        var left = Array.Empty<OrderApiResponse>();
        await BrokerSpy.UntilAsync(async () =>
        {
            left = await OrdersOfAsync(host, deleted);
            return left.Length == 1;
        }, TimeSpan.FromSeconds(30), "the finished orders of the deleted account removed");
        // The order in flight is stopped, not deleted: a customer cannot cancel in Shipping, a deleted account's
        // order is stopped there too, because nobody is left to receive the grams. Its row stays for the saga
        // replies that are still on their way; identity-service's second announcement removes it.
        Assert.Equal(inFlight, left[0].Id);
        Assert.Equal("Failed", left[0].Status);
        Assert.Equal(1, await CountOutboxAsync(inFlight, nameof(OrderStockReleaseEvent)));
        Assert.Equal(1, await CountOutboxAsync(inFlight, nameof(PaymentRefundRequestedEvent)));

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
