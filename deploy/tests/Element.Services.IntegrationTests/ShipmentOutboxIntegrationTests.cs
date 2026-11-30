using System.Text.Json;
using Element.Services.IntegrationTests.Infrastructure;
using Element.Services.Shipment.API;
using Element.Services.Shipment.Infrastructure.Data;
using Element.Shared.Events;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;

namespace Element.Services.IntegrationTests;

/// <summary>
/// shipment-service against real Postgres and RabbitMQ (ADR 0003): concurrent and redelivered requests for one
/// order open exactly one shipment and every reply carries its tracking number; a redelivery cannot slip past
/// the inbox; the database refuses a shipped row without a tracking number; a deleted account loses its shipments.
/// </summary>
[Trait("Category", "Integration")]
public class ShipmentOutboxIntegrationTests : IClassFixture<IntegrationTestContainers>
{
    private const string DispatchedUrn = "urn:message:Element.Shared.Events:ShipmentDispatchedEvent";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);

    private readonly IntegrationTestContainers _containers;

    public ShipmentOutboxIntegrationTests(IntegrationTestContainers containers)
    {
        _containers = containers;
    }

    [Fact]
    public async Task ConcurrentAndRedeliveredRequests_OpenOneShipment_AndEveryReplyHasItsTrackingNumber()
    {
        await using var app = await StartShipmentAsync();
        await using var spy = await BrokerSpy.ListenAsync(_containers, nameof(ShipmentDispatchedEvent));
        var orderId = Guid.NewGuid();
        var request = new { orderId, customerId = Guid.NewGuid().ToString(), elementSymbol = "Au", quantity = 2m };
        var messageIds = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToList();

        // Five saga retries (new message ids) race each other, and the first one is also redelivered by the broker.
        await Task.WhenAll(messageIds.Append(messageIds[0]).Select(messageId =>
            BrokerSpy.PublishAsync(_containers, nameof(ShipmentRequestedEvent), request, messageId)));

        var replies = new List<JsonElement>();
        // Wait for distinct replies, which is what the assertion below counts: the requests that lose the
        // race for the unique index answer five seconds later (message retry), after the first copies.
        await BrokerSpy.UntilAsync(async () =>
        {
            replies.AddRange(await spy.DrainAsync());
            return ReplyIds(replies).Distinct().Count() >= messageIds.Count;
        }, Timeout, "one reply per distinct request message");
        await Task.Delay(TimeSpan.FromSeconds(3));
        replies.AddRange(await spy.DrainAsync());

        var stored = await ReadTrackingNumbersAsync(orderId);
        var trackingNumber = Assert.Single(stored);
        // The outbox delivers at least once, so the same reply (same messageId) may reach the broker twice and
        // the saga drops it by that id. What must hold is one distinct reply per distinct request: the
        // redelivered copy must not be answered a second time. It was, about once in ten runs (6 distinct
        // replies in 8 copies), until the inbox row got a concurrency token PostgreSQL really changes; see
        // InboxRow_ChangedByARedelivery_RejectsTheStaleCopy. A failure prints the ids.
        var replyIds = ReplyIds(replies);
        Assert.True(replyIds.Distinct().Count() == messageIds.Count,
            $"Expected {messageIds.Count} distinct replies, got {replyIds.Distinct().Count()} in {replyIds.Count} copies: {string.Join(", ", replyIds)}");
        Assert.All(replies, reply =>
        {
            Assert.Equal(DispatchedUrn, reply.GetProperty("messageType")[0].GetString());
            Assert.True(Guid.TryParse(reply.GetProperty("messageId").GetString(), out _));
            Assert.Equal(trackingNumber, reply.GetProperty("message").GetProperty("trackingNumber").GetString());
        });
    }

    /// <summary>The MassTransit message id of each captured reply, duplicates included.</summary>
    private static List<string?> ReplyIds(IEnumerable<JsonElement> replies) =>
        replies.Select(reply => reply.GetProperty("messageId").GetString()).ToList();

    [Fact]
    public async Task InboxRow_ChangedByARedelivery_RejectsTheStaleCopy()
    {
        await using var app = await StartShipmentAsync();

        await InboxConcurrencyAssert.RejectsTheStaleCopyAsync<ShipmentDbContext>(app.Services);
    }

    [Fact]
    public async Task Database_RejectsAShippedRowWithoutTrackingNumber()
    {
        await using (await StartShipmentAsync())
        {
        }

        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            INSERT INTO "Shipments" ("Id", "OrderId", "CustomerId", "ElementSymbol", "Quantity", "Status", "CreatedAt")
            VALUES (gen_random_uuid(), gen_random_uuid(), 'c', 'Au', 1, 'Shipped', now())
            """, connection);

        var violation = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, violation.SqlState);
    }

    [Fact]
    public async Task DeletedAccount_LosesItsShipments_AndNobodyElseDoes()
    {
        await using var app = await StartShipmentAsync();
        var deleted = Guid.NewGuid();
        var other = Guid.NewGuid();
        var deletedOrder = Guid.NewGuid();
        var otherOrder = Guid.NewGuid();
        // The saga sends the customer id as text; this one arrives in upper case.
        await BrokerSpy.PublishAsync(_containers, nameof(ShipmentRequestedEvent),
            new { orderId = deletedOrder, customerId = deleted.ToString().ToUpperInvariant(), elementSymbol = "Au", quantity = 2m }, Guid.NewGuid());
        await BrokerSpy.PublishAsync(_containers, nameof(ShipmentRequestedEvent),
            new { orderId = otherOrder, customerId = other.ToString(), elementSymbol = "Fe", quantity = 1m }, Guid.NewGuid());
        await BrokerSpy.UntilAsync(async () =>
            (await ReadTrackingNumbersAsync(deletedOrder)).Count == 1 && (await ReadTrackingNumbersAsync(otherOrder)).Count == 1,
            Timeout, "both shipments opened");

        // identity-service announces a deletion twice; the test plays its part.
        var announcement = new { userId = deleted, deletedAt = DateTime.UtcNow };
        await BrokerSpy.PublishAsync(_containers, nameof(UserDeletedEvent), announcement, Guid.NewGuid());
        await BrokerSpy.PublishAsync(_containers, nameof(UserDeletedEvent), announcement, Guid.NewGuid());

        await BrokerSpy.UntilAsync(async () => (await ReadTrackingNumbersAsync(deletedOrder)).Count == 0,
            Timeout, "the deleted account's shipment removed");
        Assert.Single(await ReadTrackingNumbersAsync(otherOrder));
    }

    private string ConnectionString => IntegrationTestSettings.BuildPostgresConnection(_containers, "element_shipment_db");

    private async Task<WebApplicationFactory<ShipmentApiMarker>> StartShipmentAsync()
    {
        var factory = new WebApplicationFactory<ShipmentApiMarker>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("ConnectionStrings:DefaultConnection", ConnectionString);
                IntegrationTestSettings.RabbitMqSettings(_containers)(builder);
            });

        var client = factory.CreateClient();
        await BrokerSpy.UntilAsync(async () => (await client.GetAsync("/health/ready")).IsSuccessStatusCode,
            Timeout, "shipment /health/ready");
        return factory;
    }

    private async Task<List<string>> ReadTrackingNumbersAsync(Guid orderId)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """SELECT "TrackingNumber" FROM "Shipments" WHERE "OrderId" = @id""", connection);
        command.Parameters.AddWithValue("id", orderId);
        var numbers = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            numbers.Add(reader.GetString(0));
        }

        return numbers;
    }
}
