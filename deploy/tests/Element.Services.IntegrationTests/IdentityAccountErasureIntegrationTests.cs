using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Element.Services.Identity.API.Controllers;
using Element.Services.Identity.Core.DTOs;
using Element.Services.IntegrationTests.Infrastructure;
using Element.Services.Shipment.API;
using Element.Shared.Events;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;

namespace Element.Services.IntegrationTests;

/// <summary>
/// Account deletion as the other services hear about it (review finding 7), on real Postgres and RabbitMQ:
/// the delete and its UserDeletedEvent are one write through the outbox, the event is announced a second time
/// after the follow-up delay, the real order and shipment services delete the account's rows when they hear it,
/// a delete that is refused announces nothing, and without a broker accounts keep working while the
/// announcement waits in the outbox.
/// </summary>
[Trait("Category", "Integration")]
public class IdentityAccountErasureIntegrationTests : IClassFixture<IntegrationTestContainers>
{
    private const string Password = "Password1!";
    private const string DeleteConfirmation = "HESABIMI SİL";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    /// <summary>
    /// Milliseconds after which a test has failed. An announcement that is sent inside the delete instead of through
    /// the outbox waits for a broker that is not there, and so does the host when it is stopped.
    /// </summary>
    private const int LongestTest = 180_000;
    private static readonly TimeSpan FollowUpAfter = TimeSpan.FromSeconds(4);
    /// <summary>A port nothing listens on: the broker as the service sees it while RabbitMQ is down.</summary>
    private const string ClosedPort = "1";
    /// <summary>Nothing listens here; these tests never need catalog prices.</summary>
    private const string UnreachableCatalogUrl = "http://127.0.0.1:59999";
    private const string IdentityDatabase = "element_identity_db";
    private const string OrderDatabase = "element_order_db";
    private const string ShipmentDatabase = "element_shipment_db";

    private readonly IntegrationTestContainers _containers;

    public IdentityAccountErasureIntegrationTests(IntegrationTestContainers containers)
    {
        _containers = containers;
    }

    [Fact(Timeout = LongestTest)]
    public async Task DeletedAccount_IsAnnouncedWithTheDelete_AndOnceMoreAfterTheFollowUpDelay()
    {
        await using var spy = await BrokerSpy.ListenAsync(_containers, nameof(UserDeletedEvent));
        await using var app = CreateFactory();
        var client = app.CreateClient();
        var (userId, token) = await RegisterAsync(client);
        // Another account that is not deleted: nothing may be announced for it.
        var (bystanderId, _) = await RegisterAsync(client);

        var deletedAfter = DateTime.UtcNow;
        (await DeleteAsync(client, token, Password)).EnsureSuccessStatusCode();

        // Other tests of this class delete accounts in the same database, and a follow-up they left behind
        // may be sent by this host. Everything is read, only this account's announcements are counted.
        var heard = new List<JsonElement>();
        async Task<List<JsonElement>> AnnouncementsAsync()
        {
            heard.AddRange(await spy.DrainAsync());
            return heard.Where(envelope => IsAbout(envelope, userId)).ToList();
        }

        // First announcement: sent by the outbox right after the delete committed.
        await BrokerSpy.UntilAsync(async () => (await AnnouncementsAsync()).Count >= 1, Timeout, "the first UserDeletedEvent");
        var first = (await AnnouncementsAsync())[0];
        var deletedAt = first.GetProperty("message").GetProperty("deletedAt").GetDateTime().ToUniversalTime();
        Assert.InRange(deletedAt, deletedAfter.AddSeconds(-1), DateTime.UtcNow);
        Assert.Equal(0L, await ScalarAsync<long>("SELECT count(*) FROM \"AspNetUsers\" WHERE \"Id\" = @id", userId));

        // Second announcement: the same deletion again, for what an order in flight wrote in between.
        await BrokerSpy.UntilAsync(async () => (await AnnouncementsAsync()).Count >= 2, Timeout, "the follow-up UserDeletedEvent");
        var second = (await AnnouncementsAsync())[1];
        Assert.Equal(deletedAt, second.GetProperty("message").GetProperty("deletedAt").GetDateTime().ToUniversalTime());
        Assert.NotEqual(first.GetProperty("messageId").GetGuid(), second.GetProperty("messageId").GetGuid());
        Assert.True(second.GetProperty("sentTime").GetDateTime().ToUniversalTime() >= deletedAt + FollowUpAfter - TimeSpan.FromSeconds(1),
            "the follow-up must wait for the delay");

        // And that is all: the follow-up is sent once, and nothing is announced for the account that stayed.
        await Task.Delay(FollowUpAfter + TimeSpan.FromSeconds(3));
        Assert.Equal(2, (await AnnouncementsAsync()).Count);
        Assert.DoesNotContain(heard, envelope => IsAbout(envelope, bystanderId));
        Assert.Equal(1L, await ScalarAsync<long>(
            "SELECT count(*) FROM \"AccountErasures\" WHERE \"UserId\" = @id AND \"FollowUpSentAt\" IS NOT NULL", userId));
    }

    [Fact(Timeout = LongestTest)]
    public async Task DeletedAccount_LosesItsOrdersAndShipments_InTheServicesThatKeepThem()
    {
        // The real order-service (Node) and shipment-service listen on the same broker as identity-service.
        await using var orders = new OrderNodeTestHost();
        await orders.StartAsync(_containers, UnreachableCatalogUrl);
        await using var shipments = await StartShipmentAsync();
        await using var app = CreateFactory();
        var client = app.CreateClient();
        var (userId, token) = await RegisterAsync(client);
        var (bystanderId, _) = await RegisterAsync(client);
        foreach (var customer in new[] { userId, bystanderId })
        {
            await ExecuteAsync(OrderDatabase, """
                INSERT INTO orders (id, customer_id, element_symbol, quantity, total_price, status)
                VALUES (gen_random_uuid(), @id, 'AU', 1, 10, 'Completed')
                """, customer);
            await ExecuteAsync(ShipmentDatabase, """
                INSERT INTO "Shipments" ("Id", "OrderId", "CustomerId", "ElementSymbol", "Quantity", "Status", "CreatedAt")
                VALUES (gen_random_uuid(), gen_random_uuid(), @id::text, 'Au', 1, 'Failed', now())
                """, customer);
        }

        (await DeleteAsync(client, token, Password)).EnsureSuccessStatusCode();

        await BrokerSpy.UntilAsync(async () => await ShipmentsOfAsync(userId) == 0, Timeout, "the deleted account's shipments removed");
        // order-service notes the account at once and erases its orders 10 minutes later, so that a late answer to
        // one of them still finds it (ADR 0006). Those minutes pass here.
        await BrokerSpy.UntilAsync(async () => await ScalarAsync<long>(OrderDatabase,
                "SELECT count(*) FROM deleted_customers WHERE customer_id = @id", userId) == 1,
            Timeout, "the deleted account noted by order-service");
        await ExecuteAsync(OrderDatabase,
            "UPDATE deleted_customers SET announced_at = announced_at - INTERVAL '11 minutes' WHERE customer_id = @id", userId);
        await BrokerSpy.UntilAsync(async () => await OrdersOfAsync(userId) == 0, Timeout, "the deleted account's orders removed");
        Assert.Equal(1L, await OrdersOfAsync(bystanderId));
        Assert.Equal(1L, await ShipmentsOfAsync(bystanderId));
    }

    private Task<long> OrdersOfAsync(Guid customerId) =>
        ScalarAsync<long>(OrderDatabase, "SELECT count(*) FROM orders WHERE customer_id = @id", customerId);

    private Task<long> ShipmentsOfAsync(Guid customerId) =>
        ScalarAsync<long>(ShipmentDatabase, "SELECT count(*) FROM \"Shipments\" WHERE \"CustomerId\" = @id::text", customerId);

    private async Task<WebApplicationFactory<ShipmentApiMarker>> StartShipmentAsync()
    {
        var factory = new WebApplicationFactory<ShipmentApiMarker>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:DefaultConnection",
                IntegrationTestSettings.BuildPostgresConnection(_containers, ShipmentDatabase));
            IntegrationTestSettings.RabbitMqSettings(_containers)(builder);
        });
        var client = factory.CreateClient();
        await BrokerSpy.UntilAsync(async () => (await client.GetAsync("/health/ready")).IsSuccessStatusCode,
            Timeout, "shipment /health/ready");
        return factory;
    }

    [Fact(Timeout = LongestTest)]
    public async Task RefusedDelete_KeepsTheAccount_AndAnnouncesNothing()
    {
        await using var spy = await BrokerSpy.ListenAsync(_containers, nameof(UserDeletedEvent));
        await using var app = CreateFactory();
        var client = app.CreateClient();
        var (userId, token) = await RegisterAsync(client);

        var refused = await DeleteAsync(client, token, "not-the-password");

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        await Task.Delay(FollowUpAfter + TimeSpan.FromSeconds(3));
        Assert.DoesNotContain(await spy.DrainAsync(), envelope => envelope.GetProperty("message").GetProperty("userId").GetGuid() == userId);
        Assert.Equal(1L, await ScalarAsync<long>("SELECT count(*) FROM \"AspNetUsers\" WHERE \"Id\" = @id", userId));
        Assert.Equal(0L, await ScalarAsync<long>("SELECT count(*) FROM \"AccountErasures\" WHERE \"UserId\" = @id", userId));
    }

    [Fact(Timeout = LongestTest)]
    public async Task WithoutABroker_AccountsStillWork_AndTheDeletionIsAnnouncedOnceTheBrokerIsBack()
    {
        await using var spy = await BrokerSpy.ListenAsync(_containers, nameof(UserDeletedEvent));
        Guid userId;
        await using (var offline = CreateFactory(builder => builder.UseSetting("RabbitMQ:Port", ClosedPort)))
        {
            var client = offline.CreateClient();
            // Long for a delete, short for a request that waits for the broker.
            client.Timeout = TimeSpan.FromSeconds(20);
            // Registering, signing in and deleting need the database only; /health says so with 200 (Degraded).
            (userId, var token) = await RegisterAsync(client);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
            (await DeleteAsync(client, token, Password)).EnsureSuccessStatusCode();

            await Task.Delay(TimeSpan.FromSeconds(2));
            Assert.DoesNotContain(await spy.DrainAsync(), envelope => IsAbout(envelope, userId));
        }

        // The event waited in the outbox; a service that reaches the broker sends it.
        await using var online = CreateFactory();
        online.CreateClient();
        var announced = false;
        await BrokerSpy.UntilAsync(async () =>
        {
            announced |= (await spy.DrainAsync()).Any(envelope => IsAbout(envelope, userId));
            return announced;
        }, Timeout, "the UserDeletedEvent of a deletion made while the broker was down");
    }

    private static bool IsAbout(JsonElement envelope, Guid userId) =>
        envelope.GetProperty("message").GetProperty("userId").GetGuid() == userId;

    private WebApplicationFactory<AuthController> CreateFactory(Action<Microsoft.AspNetCore.Hosting.IWebHostBuilder>? overrides = null) =>
        new WebApplicationFactory<AuthController>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:DefaultConnection", ConnectionString);
            builder.UseSetting("JwtSettings:Secret", "IntegrationTestSecretKey_Minimum32Chars!");
            builder.UseSetting("INTERNAL_API_KEY", "test-internal-key");
            // Seconds instead of the production half hour.
            builder.UseSetting("AccountErasure:FollowUpAfter", FollowUpAfter.ToString());
            builder.UseSetting("AccountErasure:CheckEvery", "00:00:01");
            IntegrationTestSettings.RabbitMqSettings(_containers)(builder);
            overrides?.Invoke(builder);
        });

    private string ConnectionString => IntegrationTestSettings.BuildPostgresConnection(_containers, IdentityDatabase);

    private async Task<(Guid UserId, string Token)> RegisterAsync(HttpClient client)
    {
        var email = $"erase-{Guid.NewGuid():N}@test.local";
        (await client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, Password, "Test", "User"))).EnsureSuccessStatusCode();
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, Password));
        login.EnsureSuccessStatusCode();
        var token = (await login.Content.ReadFromJsonAsync<AuthResponse>())!.Token;

        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT \"Id\" FROM \"AspNetUsers\" WHERE \"Email\" = @email", connection);
        command.Parameters.AddWithValue("email", email);
        return ((Guid)(await command.ExecuteScalarAsync())!, token);
    }

    private static Task<HttpResponseMessage> DeleteAsync(HttpClient client, string token, string password)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/delete")
        {
            Content = JsonContent.Create(new { password, confirmation = DeleteConfirmation }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(request);
    }

    private Task<T> ScalarAsync<T>(string sql, Guid id) => ScalarAsync<T>(IdentityDatabase, sql, id);

    private async Task ExecuteAsync(string database, string sql, Guid id)
    {
        await using var connection = new NpgsqlConnection(IntegrationTestSettings.BuildPostgresConnection(_containers, database));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<T> ScalarAsync<T>(string database, string sql, Guid id)
    {
        await using var connection = new NpgsqlConnection(IntegrationTestSettings.BuildPostgresConnection(_containers, database));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        return (T)(await command.ExecuteScalarAsync())!;
    }
}
