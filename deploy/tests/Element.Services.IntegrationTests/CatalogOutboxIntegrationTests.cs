using System.Text.Json;
using Element.Services.Element.API.Controllers;
using Element.Services.Element.Core.Application;
using Element.Services.Element.Core.Domain;
using Element.Services.Element.Infrastructure.Persistence;
using Element.Services.IntegrationTests.Infrastructure;
using Element.Shared.Events;
using MassTransit;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Element.Services.IntegrationTests;

/// <summary>
/// catalog-service against real Postgres and RabbitMQ (ADR 0003): concurrent price nudges never lose an update,
/// a price change and its event commit or roll back together, a redelivered message moves the price once
/// (also when it overlaps the first delivery: the inbox row rejects the stale copy),
/// the database rejects a non-positive price, and the outbox migration can run again on an existing database.
/// </summary>
[Trait("Category", "Integration")]
public class CatalogOutboxIntegrationTests : IClassFixture<IntegrationTestContainers>
{
    private const string PriceChanged = nameof(ElementPricesChangedEvent);
    private const string PriceChangedUrn = "urn:message:Element.Shared.Events:ElementPricesChangedEvent";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly IntegrationTestContainers _containers;

    public CatalogOutboxIntegrationTests(IntegrationTestContainers containers)
    {
        _containers = containers;
    }

    [Fact]
    public async Task ConcurrentCompletedOrders_EachMoveThePriceOnce_WithoutLostUpdates()
    {
        await using var app = await StartCatalogAsync();
        await using var spy = await BrokerSpy.ListenAsync(_containers, PriceChanged);
        var (startPrice, depth) = await ReadElementAsync("Au");
        const int orders = 12;
        const decimal grams = 5m;
        var orderIds = Enumerable.Range(0, orders).Select(_ => Guid.NewGuid()).ToList();

        // Every order arrives twice under different message ids (the saga retried): 24 concurrent deliveries.
        await Task.WhenAll(orderIds.Concat(orderIds).Select(orderId => BrokerSpy.PublishAsync(_containers,
            nameof(OrderCompletedEvent), new { orderId, elementSymbol = "Au", quantity = grams }, Guid.NewGuid())));

        var events = new List<JsonElement>();
        await BrokerSpy.UntilAsync(async () =>
        {
            events.AddRange(await spy.DrainAsync());
            return events.Count >= orders;
        }, Timeout, $"{orders} price events");
        await Task.Delay(TimeSpan.FromSeconds(3));
        events.AddRange(await spy.DrainAsync());

        var expected = startPrice;
        for (var i = 0; i < orders; i++)
        {
            expected = MarketMaker.NextLast(expected, grams, Math.Max(depth, grams), TradeSide.Buy);
        }

        Assert.Equal(expected, (await ReadElementAsync("Au")).Price);
        Assert.Equal(orders, await CountAsync("""SELECT count(*) FROM "StockReservations" WHERE "OrderId" = ANY(@ids)""", orderIds.ToArray()));
        Assert.Equal(orders, events.Count);
        Assert.All(events, AssertMassTransitEnvelope);
    }

    [Fact]
    public async Task RedeliveredSale_SameMessageId_MovesThePriceOnce()
    {
        await using var app = await StartCatalogAsync();
        await using var spy = await BrokerSpy.ListenAsync(_containers, PriceChanged);
        var (startPrice, depth) = await ReadElementAsync("Ag");
        var messageId = Guid.NewGuid();
        var sale = new { elementSymbol = "Ag", grams = 3m, customerId = Guid.NewGuid() };

        await BrokerSpy.PublishAsync(_containers, nameof(ElementSoldEvent), sale, messageId);
        await BrokerSpy.PublishAsync(_containers, nameof(ElementSoldEvent), sale, messageId);

        var events = new List<JsonElement>();
        await BrokerSpy.UntilAsync(async () =>
        {
            events.AddRange(await spy.DrainAsync());
            return events.Count >= 1;
        }, Timeout, "the price event of the sale");
        await Task.Delay(TimeSpan.FromSeconds(3));
        events.AddRange(await spy.DrainAsync());

        // The outbox delivers at least once: when the redelivery races the first delivery, the same envelope
        // (same messageId) can reach the broker twice, and consumers drop it by that id. What must hold is
        // one distinct event, one price move and one inbox row; counting raw copies made this test flaky.
        Assert.Single(events.Select(envelope => envelope.GetProperty("messageId").GetString()).Distinct());
        Assert.Equal(MarketMaker.NextLast(startPrice, 3m, Math.Max(depth, 3m), TradeSide.Sell), (await ReadElementAsync("Ag")).Price);
        Assert.Equal(1, await CountAsync("""SELECT count(*) FROM "InboxState" WHERE "MessageId" = @id""", messageId));
    }

    [Fact]
    public async Task InboxRow_ChangedByARedelivery_RejectsTheStaleCopy()
    {
        await using var app = await StartCatalogAsync();

        // Without this a sale redelivered while its first delivery was still running could move the price twice.
        await InboxConcurrencyAssert.RejectsTheStaleCopyAsync<ElementDbContext>(app.Services);
    }

    [Fact]
    public async Task PriceChangeAndItsEvent_RollBackTogether_AndCommitTogether()
    {
        await using var app = await StartCatalogAsync();
        await using var spy = await BrokerSpy.ListenAsync(_containers, PriceChanged);
        var (startPrice, _) = await ReadElementAsync("Cu");

        // Rolled back: neither the price nor the outbox row survives, so nothing reaches the broker.
        await NudgeCopperAsync(app, commit: false);
        await Task.Delay(TimeSpan.FromSeconds(3));
        Assert.Equal(startPrice, (await ReadElementAsync("Cu")).Price);
        Assert.Empty(await spy.DrainAsync());

        // Committed: the price changes and the delivery service then publishes exactly that price.
        var newPrice = await NudgeCopperAsync(app, commit: true);
        Assert.Equal(newPrice, (await ReadElementAsync("Cu")).Price);
        var events = new List<JsonElement>();
        await BrokerSpy.UntilAsync(async () =>
        {
            events.AddRange(await spy.DrainAsync());
            return events.Count >= 1;
        }, Timeout, "the committed price event");
        var priceEvent = Assert.Single(events);
        AssertMassTransitEnvelope(priceEvent);
        var price = Assert.Single(priceEvent.GetProperty("message").GetProperty("prices").EnumerateArray().ToList());
        Assert.Equal("Cu", price.GetProperty("symbol").GetString());
        // MassTransit's serializer writes decimals as JSON strings (StringDecimalJsonConverter), outbox or not.
        Assert.Equal(newPrice, decimal.Parse(price.GetProperty("price").GetString()!,
            System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Database_RejectsANonPositivePrice_AndTheOutboxMigrationCanRunAgain()
    {
        await using (await StartCatalogAsync())
        {
        }

        var violation = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync("""UPDATE "ChemicalElements" SET "PricePerGram" = 0 WHERE "Symbol" = 'Fe'"""));
        Assert.Equal(PostgresErrorCodes.CheckViolation, violation.SqlState);

        // Pretend the migration never ran on this (already migrated) database: startup must still succeed.
        await ExecuteAsync("""DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" LIKE '%_AddMassTransitOutbox'""");
        await using (await StartCatalogAsync())
        {
        }

        Assert.Equal(1, await CountAsync("""SELECT count(*) FROM "__EFMigrationsHistory" WHERE "MigrationId" LIKE '%_AddMassTransitOutbox'"""));
    }

    /// <summary>Settles a trade inside a transaction the caller owns, as the inbox does for a consumer, then commits it or rolls it back.</summary>
    private static async Task<decimal> NudgeCopperAsync(WebApplicationFactory<ElementsController> app, bool commit)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ElementDbContext>();
        var settle = scope.ServiceProvider.GetRequiredService<SettleHouseTrade>();

        await using var transaction = await db.Database.BeginTransactionAsync();
        var outcome = await settle.ExecuteAsync(HouseTrade.ForCompletedOrder(Guid.NewGuid(), ElementSymbol.Parse("Cu"), 10m));
        Assert.Equal(Settlement.PriceMoved, outcome);
        var price = (await db.ChemicalElements.SingleAsync(element => element.Symbol == "Cu")).PricePerGram;

        if (commit)
        {
            await transaction.CommitAsync();
        }
        else
        {
            await transaction.RollbackAsync();
        }

        return price;
    }

    /// <summary>What the Java and Node consumers read: messageId and the URN in messageType[0].</summary>
    private static void AssertMassTransitEnvelope(JsonElement envelope)
    {
        Assert.True(Guid.TryParse(envelope.GetProperty("messageId").GetString(), out _));
        Assert.Equal(PriceChangedUrn, envelope.GetProperty("messageType")[0].GetString());
    }

    private async Task<WebApplicationFactory<ElementsController>> StartCatalogAsync()
    {
        var factory = new WebApplicationFactory<ElementsController>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("ConnectionStrings:DefaultConnection", ConnectionString);
                builder.UseSetting("PriceSimulator:Enabled", "false");
                // No inventory-service here: the startup read of the shelf is off (see CatalogStockCopyIntegrationTests).
                builder.UseSetting("Inventory:BaseUrl", "");
                IntegrationTestSettings.RabbitMqSettings(_containers)(builder);
            });

        // Ready = Postgres reachable and the receive endpoints bound; publishing earlier could lose messages.
        var client = factory.CreateClient();
        await BrokerSpy.UntilAsync(async () => (await client.GetAsync("/health/ready")).IsSuccessStatusCode,
            Timeout, "catalog /health/ready");
        return factory;
    }

    private string ConnectionString => IntegrationTestSettings.BuildPostgresConnection(_containers, "element_market_db");

    private async Task<(decimal Price, decimal Depth)> ReadElementAsync(string symbol)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """SELECT "PricePerGram", "MarketDepthGrams" FROM "ChemicalElements" WHERE "Symbol" = @symbol""", connection);
        command.Parameters.AddWithValue("symbol", symbol);
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return (reader.GetDecimal(0), reader.GetDecimal(1));
    }

    private async Task<long> CountAsync(string sql, object? parameter = null)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        if (parameter is not null)
        {
            command.Parameters.AddWithValue(parameter is Guid[] ? "ids" : "id", parameter);
        }

        return (long)(await command.ExecuteScalarAsync())!;
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
