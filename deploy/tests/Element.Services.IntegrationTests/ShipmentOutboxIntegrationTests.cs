using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Element.Services.IntegrationTests.Infrastructure;
using Element.Services.Shipment.API;
using Element.Services.Shipment.Infrastructure.Consumers;
using Element.Services.Shipment.Infrastructure.Data;
using Element.Shared.Events;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace Element.Services.IntegrationTests;

/// <summary>
/// shipment-service against real Postgres and RabbitMQ (ADR 0003): concurrent and redelivered requests for one
/// order open exactly one shipment and every reply carries its tracking number; a redelivery cannot slip past
/// the inbox; the database refuses a shipped row without a tracking number; a deleted account loses its shipments;
/// a database outage delays messages and parks none.
/// </summary>
[Trait("Category", "Integration")]
public class ShipmentOutboxIntegrationTests : IClassFixture<IntegrationTestContainers>
{
    private const string InternalKey = "integration-internal-key";
    // The names in the broker of every installation. Messages wait there while the service is down or being upgraded.
    private const string RequestQueue = "shipment-requested-queue";
    private const string DeletionQueue = "shipment-user-deleted";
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
    public async Task ShipmentAndReply_CommitTogether_OrNotAtAll()
    {
        await using var app = await StartShipmentAsync();
        await using var spy = await BrokerSpy.ListenAsync(_containers, nameof(ShipmentDispatchedEvent));
        var orderId = Guid.NewGuid();
        // The reply cannot be stored. The sequence counts the attempts: nextval survives the rollback.
        await ExecuteAsync(ConnectionString, """
            CREATE SEQUENCE refused_replies;
            CREATE FUNCTION refuse_reply() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN PERFORM nextval('refused_replies'); RAISE EXCEPTION 'outbox down'; END $$;
            CREATE TRIGGER refuse_reply BEFORE INSERT ON "OutboxMessage" FOR EACH ROW EXECUTE FUNCTION refuse_reply();
            """);
        try
        {
            await BrokerSpy.PublishAsync(_containers, nameof(ShipmentRequestedEvent),
                new { orderId, customerId = Guid.NewGuid().ToString(), elementSymbol = "Au", quantity = 2m }, Guid.NewGuid());
            await BrokerSpy.UntilAsync(async () => await ScalarAsync<bool>("SELECT is_called FROM refused_replies"),
                Timeout, "an attempt to store the reply");

            Assert.Empty(await ReadTrackingNumbersAsync(orderId));
            Assert.Empty(await spy.DrainAsync());
        }
        finally
        {
            await ExecuteAsync(ConnectionString, """
                DROP TRIGGER refuse_reply ON "OutboxMessage"; DROP FUNCTION refuse_reply; DROP SEQUENCE refused_replies;
                """);
        }

        // The message was never acknowledged as handled: the next attempt opens the shipment and answers.
        await BrokerSpy.UntilAsync(async () => (await ReadTrackingNumbersAsync(orderId)).Count == 1, Timeout, "the shipment opened by a later attempt");
        var replies = new List<JsonElement>();
        await BrokerSpy.UntilAsync(async () =>
        {
            replies.AddRange(await spy.DrainAsync());
            return replies.Count > 0;
        }, Timeout, "the reply of the later attempt");
        Assert.Equal(await ReadTrackingNumbersAsync(orderId),
            [replies[0].GetProperty("message").GetProperty("trackingNumber").GetString()!]);
    }

    [Theory]
    [InlineData("shipped without a tracking number", "1, 'Shipped', NULL, now()")]
    [InlineData("shipped without a dispatch time", "1, 'Shipped', 'TRK-CHECK-1', NULL")]
    [InlineData("failed with a tracking number", "1, 'Failed', 'TRK-CHECK-2', NULL")]
    [InlineData("failed with a dispatch time", "1, 'Failed', NULL, now()")]
    [InlineData("a status nobody knows", "1, 'Lost', NULL, NULL")]
    [InlineData("no grams", "0, 'Shipped', 'TRK-CHECK-3', now()")]
    public async Task Database_RejectsARowTheDomainCouldNotHaveMade(string what, string values)
    {
        await using (await StartShipmentAsync())
        {
        }

        var violation = await Assert.ThrowsAsync<PostgresException>(() => InsertShipmentAsync(ConnectionString, values));
        Assert.True(violation.SqlState == PostgresErrorCodes.CheckViolation, $"{what}: {violation.Message}");
    }

    [Fact]
    public async Task Database_RejectsATrackingNumberThatIsAlreadyInUse()
    {
        await using (await StartShipmentAsync())
        {
        }

        await InsertShipmentAsync(ConnectionString, "1, 'Shipped', 'TRK-TAKEN', now()");

        var violation = await Assert.ThrowsAsync<PostgresException>(() => InsertShipmentAsync(ConnectionString, "1, 'Shipped', 'TRK-TAKEN', now()"));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, violation.SqlState);
        // Refused orders have no number, and there can be many of those.
        await InsertShipmentAsync(ConnectionString, "1, 'Failed', NULL, NULL");
        await InsertShipmentAsync(ConnectionString, "1, 'Failed', NULL, NULL");
    }

    [Theory]
    [InlineData("'TRK-A'", "'TRK-B'", true)]
    [InlineData("'TRK-SAME'", "'TRK-SAME'", false)] // cannot be made unique without changing a number a customer already has
    public async Task ExistingDatabase_IsUpgraded_WhateverItHolds(string firstNumber, string secondNumber, bool becomesUnique)
    {
        var connectionString = IntegrationTestSettings.BuildPostgresConnection(_containers, $"shipment_upgrade_{Guid.NewGuid():N}");
        await using var db = new ShipmentDbContext(new DbContextOptionsBuilder<ShipmentDbContext>().UseNpgsql(connectionString).Options);
        await db.GetService<IMigrator>().MigrateAsync("20261130085500_InboxStateXminConcurrencyToken");
        await InsertShipmentAsync(connectionString, $"1, 'Shipped', {firstNumber}, now()");
        await InsertShipmentAsync(connectionString, $"1, 'Shipped', {secondNumber}, now()");
        await InsertShipmentAsync(connectionString, "0, 'Shipped', 'TRK-LEGACY', NULL"); // breaks the newer rules

        await db.Database.MigrateAsync();

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """SELECT (SELECT count(*) FROM "Shipments"), indisunique FROM pg_index WHERE indexrelid = '"IX_Shipments_TrackingNumber"'::regclass""", connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal((3L, becomesUnique), (reader.GetInt64(0), reader.GetBoolean(1)));
    }

    [Fact]
    public async Task ReadApi_OnPostgres_FiltersPagesAndKeepsTheKeyCheck()
    {
        await using var app = await StartShipmentAsync();
        using var client = app.CreateClient();
        var owner = Guid.NewGuid();
        var number = $"TRK-{Guid.NewGuid():N}";
        var orderId = await InsertShipmentAsync(ConnectionString, $"1.5, 'Shipped', '{number}', now()", owner.ToString().ToUpperInvariant());
        await InsertShipmentAsync(ConnectionString, "7, 'Failed', NULL, NULL", owner.ToString());

        foreach (var path in new[] { "/api/v1/shipments", $"/api/v1/shipments/{orderId}", $"/api/v1/shipments/track/{number}" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
        }

        client.DefaultRequestHeaders.TryAddWithoutValidation("INTERNAL_API_KEY", InternalKey);
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-User-Id", owner.ToString());
        foreach (var filter in new[] { $"orderId={orderId}", $"tracking={number[4..20]}", $"q={number}", $"q={orderId.ToString()[..18]}", $"status=Shipped&tracking={number}" })
        {
            var found = JsonDocument.Parse(await client.GetStringAsync($"/api/v1/shipments?{filter}")).RootElement;
            Assert.True(found.GetProperty("count").GetInt32() == 1, filter);
            Assert.Equal(number, found.GetProperty("results")[0].GetProperty("trackingNumber").GetString());
        }

        Assert.Equal(0, JsonDocument.Parse(await client.GetStringAsync($"/api/v1/shipments?status=Failed&tracking={number}")).RootElement.GetProperty("count").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/shipments/track/{number}")).StatusCode);

        var beyond = JsonDocument.Parse(await client.GetStringAsync($"/api/v1/shipments?page={int.MaxValue}&pageSize=20")).RootElement;
        Assert.Empty(beyond.GetProperty("results").EnumerateArray());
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

        // A row from before the customer id was stored in one spelling.
        var oldOrder = await InsertShipmentAsync(ConnectionString, "1, 'Shipped', 'TRK-OLD-SPELLING', now()", deleted.ToString().ToUpperInvariant());

        // identity-service announces a deletion twice; the test plays its part.
        var announcement = new { userId = deleted, deletedAt = DateTime.UtcNow };
        await BrokerSpy.PublishAsync(_containers, nameof(UserDeletedEvent), announcement, Guid.NewGuid());
        await BrokerSpy.PublishAsync(_containers, nameof(UserDeletedEvent), announcement, Guid.NewGuid());

        await BrokerSpy.UntilAsync(async () =>
            (await ReadTrackingNumbersAsync(deletedOrder)).Count == 0 && (await ReadTrackingNumbersAsync(oldOrder)).Count == 0,
            Timeout, "the deleted account's shipments removed");
        Assert.Single(await ReadTrackingNumbersAsync(otherOrder));
    }

    [Fact]
    public async Task ShipmentOpenedAfterTheFirstAnnouncement_GoesWithTheSecond()
    {
        await using var app = await StartShipmentAsync();
        var deleted = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var announcement = new { userId = deleted, deletedAt = DateTime.UtcNow };
        await BrokerSpy.PublishAsync(_containers, nameof(UserDeletedEvent), announcement, Guid.NewGuid());

        // An order that was in flight when the account went asks for its shipment only now (ADR 0006).
        await BrokerSpy.PublishAsync(_containers, nameof(ShipmentRequestedEvent),
            new { orderId, customerId = deleted.ToString(), elementSymbol = "Au", quantity = 2m }, Guid.NewGuid());
        await BrokerSpy.UntilAsync(async () => (await ReadTrackingNumbersAsync(orderId)).Count == 1, Timeout, "the late shipment opened");

        await BrokerSpy.PublishAsync(_containers, nameof(UserDeletedEvent), announcement, Guid.NewGuid());

        await BrokerSpy.UntilAsync(async () => (await ReadTrackingNumbersAsync(orderId)).Count == 0, Timeout, "the late shipment removed");
    }

    [Fact]
    public async Task Erasure_ThatOverlapsAnotherOne_LeavesNothingBehind_AndDoesNotFail()
    {
        await using (await StartShipmentAsync())
        {
        }

        var customer = Guid.NewGuid();
        await InsertShipmentAsync(ConnectionString, "1, 'Failed', NULL, NULL", customer.ToString());
        await using var other = new NpgsqlConnection(ConnectionString);
        await other.OpenAsync();
        await using var otherErasure = await other.BeginTransactionAsync();
        await using (var delete = new NpgsqlCommand($"""DELETE FROM "Shipments" WHERE "CustomerId" = '{customer}'""", other, otherErasure))
        {
            Assert.Equal(1, await delete.ExecuteNonQueryAsync());
        }

        // Both announcements at once: this one still sees the row, waits for the lock and then finds it gone.
        await using var db = new ShipmentDbContext(new DbContextOptionsBuilder<ShipmentDbContext>().UseNpgsql(ConnectionString).Options);
        var erasure = new EfShipmentRepository(db).DeleteForCustomerAsync(customer, default);
        await BrokerSpy.UntilAsync(async () => await ScalarAsync<long>(
            "SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND datname = current_database()") > 0,
            Timeout, "the second erasure waiting for the first");
        await otherErasure.CommitAsync();

        Assert.Equal(0, await erasure);
    }

    [Fact]
    public async Task ADatabaseOutage_DelaysRequestsAndDeletions_AndParksNone()
    {
        await DeleteQueuesAsync(RequestQueue + "_error", DeletionQueue + "_error");
        await using var database = new DatabaseLine(ConnectionString);
        await using var app = await StartShipmentAsync(database.ConnectionString);
        await using var spy = await BrokerSpy.ListenAsync(_containers, nameof(ShipmentDispatchedEvent));
        var deleted = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var deletedOrder = await InsertShipmentAsync(ConnectionString, "1, 'Shipped', 'TRK-OUTAGE', now()", deleted.ToString());

        database.Cut();
        await BrokerSpy.PublishAsync(_containers, nameof(ShipmentRequestedEvent),
            new { orderId, customerId = Guid.NewGuid().ToString(), elementSymbol = "Au", quantity = 2m }, Guid.NewGuid());
        await BrokerSpy.PublishAsync(_containers, nameof(UserDeletedEvent), new { userId = deleted, deletedAt = DateTime.UtcNow }, Guid.NewGuid());
        // Longer than the retries of one delivery (3 times 5 seconds, and what a refused connection takes).
        await Task.Delay(TimeSpan.FromSeconds(30));
        Assert.Equal((0u, 0u), (await WaitingInAsync(RequestQueue + "_error"), await WaitingInAsync(DeletionQueue + "_error")));
        database.Restore();

        await BrokerSpy.UntilAsync(async () =>
            (await ReadTrackingNumbersAsync(orderId)).Count == 1 && (await ReadTrackingNumbersAsync(deletedOrder)).Count == 0,
            Timeout, "the request and the deletion handled after the outage");
        var replies = new List<JsonElement>();
        await BrokerSpy.UntilAsync(async () =>
        {
            replies.AddRange(await spy.DrainAsync());
            return replies.Count > 0;
        }, Timeout, "the reply");
        Assert.Equal(orderId, replies[0].GetProperty("message").GetProperty("orderId").GetGuid());
        Assert.Equal((0u, 0u), (await WaitingInAsync(RequestQueue + "_error"), await WaitingInAsync(DeletionQueue + "_error")));
    }

    [Theory]
    [InlineData("not-an-account-id", "Au", 2)]
    [InlineData("8d3f0b52-7d0c-4a55-9d3f-0b527d0c4a55", "Au", 0)]
    [InlineData("8d3f0b52-7d0c-4a55-9d3f-0b527d0c4a55", null, 2)]
    public async Task ARequestThatCanNeverWork_IsParkedAtOnce(string customerId, string? elementSymbol, int quantity)
    {
        await DeleteQueuesAsync(RequestQueue + "_error");
        await using var app = await StartShipmentAsync();
        var orderId = Guid.NewGuid();
        var waited = Stopwatch.StartNew();

        await BrokerSpy.PublishAsync(_containers, nameof(ShipmentRequestedEvent),
            new { orderId, customerId, elementSymbol, quantity }, Guid.NewGuid());

        await BrokerSpy.UntilAsync(async () => await WaitingInAsync(RequestQueue + "_error") == 1, Timeout, "the request parked");
        Assert.InRange(waited.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(4)); // the first retry would come after 5
        Assert.Empty(await ReadTrackingNumbersAsync(orderId));
    }

    [Fact]
    public async Task ARepeatedRequest_ForAShipmentThatCouldNotBeOpenedToday_GetsItsTrackingNumber()
    {
        await using var app = await StartShipmentAsync();
        await using var spy = await BrokerSpy.ListenAsync(_containers, nameof(ShipmentDispatchedEvent));
        // Written by an older version, which took any text as the customer.
        var orderId = await InsertShipmentAsync(ConnectionString, "1, 'Shipped', 'TRK-OLD-OWNER', now()", "demo");

        await BrokerSpy.PublishAsync(_containers, nameof(ShipmentRequestedEvent),
            new { orderId, customerId = "demo", elementSymbol = "Au", quantity = 1m }, Guid.NewGuid());

        var replies = new List<JsonElement>();
        await BrokerSpy.UntilAsync(async () =>
        {
            replies.AddRange(await spy.DrainAsync());
            return replies.Count > 0;
        }, TimeSpan.FromSeconds(20), "the reply");
        Assert.Equal("TRK-OLD-OWNER", replies[0].GetProperty("message").GetProperty("trackingNumber").GetString());
    }

    [Theory]
    [InlineData("0, 'Shipped', 'TRK-OLD', now()", "TRK-OLD")]
    [InlineData("1, 'Shipped', 'TRK-OLD', NULL", "TRK-OLD")]
    [InlineData("1, 'Shipped', NULL, NULL", "")] // the saga completes the order and shows no number
    [InlineData("1, 'Failed', 'TRK-OLD', NULL", null)]
    public async Task ADecisionFromBeforeTheConstraints_StillStands(string values, string? expectedNumber)
    {
        var connectionString = IntegrationTestSettings.BuildPostgresConnection(_containers, $"shipment_old_{Guid.NewGuid():N}");
        await using var db = new ShipmentDbContext(new DbContextOptionsBuilder<ShipmentDbContext>().UseNpgsql(connectionString).Options);
        var migrations = db.Database.GetMigrations().ToList();
        await db.GetService<IMigrator>().MigrateAsync(migrations.Single(name => name.EndsWith("_AddShipmentIndexes", StringComparison.Ordinal)));
        var orderId = await InsertShipmentAsync(connectionString, values, customerId: "demo");
        await db.Database.MigrateAsync();

        var outcome = await new EfShipmentRepository(db).FindOutcomeAsync(orderId, default);

        Assert.Equal(expectedNumber, outcome!.Match(shipped => shipped.TrackingNumber.Value, _ => (string?)null));
        Assert.Null(await new EfShipmentRepository(db).FindOutcomeAsync(Guid.NewGuid(), default));
    }

    [Fact]
    public async Task MessagesThatWaitedForAnUpgrade_AreTakenFromTheQueuesTheyWaitIn()
    {
        await using (await StartShipmentAsync())
        {
            // Creates the tables.
        }

        // This version's own queues go: under another name they would get a copy of the messages below and hide the change.
        await DeleteQueuesAsync(ShipmentRequestedConsumer.QueueName, UserDeletedConsumer.QueueName);

        var orderId = Guid.NewGuid();
        var deleted = Guid.NewGuid();
        var deletedOrder = await InsertShipmentAsync(ConnectionString, "1, 'Failed', NULL, NULL", deleted.ToString());
        await using (var connection = await ConnectToBrokerAsync())
        await using (var channel = await connection.CreateChannelAsync())
        {
            await channel.ExchangeDeclareAsync("Element.Shared.Events:" + nameof(ShipmentRequestedEvent), ExchangeType.Fanout, durable: true);
            await channel.ExchangeDeclareAsync("Element.Shared.Events:" + nameof(UserDeletedEvent), ExchangeType.Fanout, durable: true);
            await channel.QueueDeclareAsync(RequestQueue, durable: true, exclusive: false, autoDelete: false);
            await channel.QueueDeclareAsync(DeletionQueue, durable: true, exclusive: false, autoDelete: false);
            await channel.QueueBindAsync(RequestQueue, "Element.Shared.Events:" + nameof(ShipmentRequestedEvent), string.Empty);
            await channel.QueueBindAsync(DeletionQueue, "Element.Shared.Events:" + nameof(UserDeletedEvent), string.Empty);
            await BrokerSpy.PublishAsync(_containers, nameof(ShipmentRequestedEvent),
                new { orderId, customerId = Guid.NewGuid().ToString(), elementSymbol = "Au", quantity = 2m }, Guid.NewGuid());
            await BrokerSpy.PublishAsync(_containers, nameof(UserDeletedEvent), new { userId = deleted, deletedAt = DateTime.UtcNow }, Guid.NewGuid());
            await BrokerSpy.UntilAsync(async () => await WaitingInAsync(RequestQueue) == 1 && await WaitingInAsync(DeletionQueue) == 1, Timeout, "both messages waiting");
            // A service that listens elsewhere must not get them through the exchanges either.
            await channel.QueueUnbindAsync(RequestQueue, "Element.Shared.Events:" + nameof(ShipmentRequestedEvent), string.Empty);
            await channel.QueueUnbindAsync(DeletionQueue, "Element.Shared.Events:" + nameof(UserDeletedEvent), string.Empty);
        }

        await using var next = await StartShipmentAsync();

        await BrokerSpy.UntilAsync(async () => (await ReadTrackingNumbersAsync(orderId)).Count == 1, Timeout, "the waiting request handled");
        await BrokerSpy.UntilAsync(async () => await ScalarAsync<long>($"""SELECT count(*) FROM "Shipments" WHERE "OrderId" = '{deletedOrder}'""") == 0,
            Timeout, "the waiting deletion handled");
    }

    private string ConnectionString => IntegrationTestSettings.BuildPostgresConnection(_containers, "element_shipment_db");

    private async Task<WebApplicationFactory<ShipmentApiMarker>> StartShipmentAsync(string? connectionString = null)
    {
        var factory = new WebApplicationFactory<ShipmentApiMarker>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("ConnectionStrings:DefaultConnection", connectionString ?? ConnectionString);
                builder.UseSetting("INTERNAL_API_KEY", InternalKey);
                IntegrationTestSettings.RabbitMqSettings(_containers)(builder);
            });

        var client = factory.CreateClient();
        await BrokerSpy.UntilAsync(async () => (await client.GetAsync("/health/ready")).IsSuccessStatusCode,
            Timeout, "shipment /health/ready");
        return factory;
    }

    private Task<IConnection> ConnectToBrokerAsync() =>
        new ConnectionFactory { HostName = _containers.RabbitHost, Port = _containers.RabbitPort }.CreateConnectionAsync();

    private async Task DeleteQueuesAsync(params string[] queues)
    {
        await using var connection = await ConnectToBrokerAsync();
        await using var channel = await connection.CreateChannelAsync();
        foreach (var queue in queues)
        {
            await channel.QueueDeleteAsync(queue);
        }
    }

    /// <summary>Messages waiting in a queue; none when the queue was never needed.</summary>
    private async Task<uint> WaitingInAsync(string queue)
    {
        await using var connection = await ConnectToBrokerAsync();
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

    /// <summary>Writes one row past the service; <paramref name="values"/> are its grams, status, tracking number and dispatch time.</summary>
    private static async Task<Guid> InsertShipmentAsync(string connectionString, string values, string? customerId = null)
    {
        var orderId = Guid.NewGuid();
        await ExecuteAsync(connectionString, $"""
            INSERT INTO "Shipments" ("Id", "OrderId", "CustomerId", "ElementSymbol", "CreatedAt", "Quantity", "Status", "TrackingNumber", "DispatchedAt")
            VALUES (gen_random_uuid(), '{orderId}', '{customerId ?? Guid.NewGuid().ToString()}', 'Au', now(), {values})
            """);
        return orderId;
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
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

    /// <summary>
    /// The way to the database, which a test can cut: open connections break and new ones are refused, as when
    /// PostgreSQL restarts. (The container itself would come back on another port.)
    /// </summary>
    private sealed class DatabaseLine : IAsyncDisposable
    {
        private readonly NpgsqlConnectionStringBuilder _target;
        private readonly ConcurrentBag<TcpClient> _open = [];
        private readonly int _port;
        private TcpListener _listener;

        public DatabaseLine(string connectionString)
        {
            _target = new NpgsqlConnectionStringBuilder(connectionString);
            _listener = Listen(0);
            _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        }

        public string ConnectionString => new NpgsqlConnectionStringBuilder(_target.ConnectionString) { Host = "127.0.0.1", Port = _port }.ConnectionString;

        public void Cut()
        {
            _listener.Stop();
            while (_open.TryTake(out var client))
            {
                client.Dispose();
            }
        }

        public void Restore() => _listener = Listen(_port);

        public ValueTask DisposeAsync()
        {
            Cut();
            return ValueTask.CompletedTask;
        }

        private TcpListener Listen(int port)
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            _ = AcceptAsync(listener);
            return listener;
        }

        private async Task AcceptAsync(TcpListener listener)
        {
            try
            {
                while (true)
                {
                    _ = RelayAsync(await listener.AcceptTcpClientAsync());
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException)
            {
                // Cut.
            }
        }

        private async Task RelayAsync(TcpClient client)
        {
            var server = new TcpClient();
            _open.Add(client);
            _open.Add(server);
            try
            {
                await server.ConnectAsync(_target.Host!, _target.Port);
                await Task.WhenAny(
                    client.GetStream().CopyToAsync(server.GetStream()),
                    server.GetStream().CopyToAsync(client.GetStream()));
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
            {
                // Cut.
            }
            finally
            {
                client.Dispose();
                server.Dispose();
            }
        }
    }
}
