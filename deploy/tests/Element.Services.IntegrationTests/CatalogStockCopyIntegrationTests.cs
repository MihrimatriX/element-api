using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Element.Services.Element.API.Controllers;
using Element.Services.Element.Core.Application.Ports;
using Element.Services.Element.Infrastructure.Inventory;
using Element.Services.IntegrationTests.Infrastructure;
using Element.Shared.Events;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Element.Services.IntegrationTests;

/// <summary>
/// catalog-service's copy of the stock against real Postgres and RabbitMQ (review finding 5): levels announced by
/// inventory-service reach the element rows and the ticker, an older level arriving late changes nothing, the
/// whole-shelf read at startup fills in every other element, and none of it touches the market depth the price
/// model uses. inventory-service itself is not running: the tests send what it sends.
/// </summary>
[Trait("Category", "Integration")]
public class CatalogStockCopyIntegrationTests : IClassFixture<IntegrationTestContainers>
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly IntegrationTestContainers _containers;

    public CatalogStockCopyIntegrationTests(IntegrationTestContainers containers)
    {
        _containers = containers;
    }

    [Fact]
    public async Task AnnouncedLevel_ReachesTheRowAndTheTicker_AndALateOlderLevelChangesNothing()
    {
        await using var app = await StartCatalogAsync();
        var depthBefore = (await ReadStockAsync("Pt")).Depth;

        // As inventory-service sends it: upper-case symbol, grams as JSON numbers.
        await PublishLevelAsync(new { symbol = "PT", stockGrams = 99_990.5m, reservedGrams = 10.25m, version = 2 });
        await BrokerSpy.UntilAsync(async () => (await ReadStockAsync("Pt")).Version == 2, Timeout, "the level of version 2 in the element row");

        // The level of the earlier change arrives after the later one (another consumer, a retry, a redelivery).
        var lateMessageId = await PublishLevelAsync(new { symbol = "PT", stockGrams = 100_000m, reservedGrams = 0m, version = 1 });
        await BrokerSpy.UntilAsync(async () => await CountAsync(
            """SELECT count(*) FROM "InboxState" WHERE "MessageId" = @id AND "Consumed" IS NOT NULL""", lateMessageId) == 1,
            Timeout, "the late level to be consumed");

        var copy = await ReadStockAsync("Pt");
        Assert.Equal((99_990.5m, 10.25m, 2L), (copy.Stock, copy.Reserved, copy.Version));
        Assert.Equal(depthBefore, copy.Depth);

        // The ticker reads the element row directly (it is not cached), so it shows the copy at once.
        var ticker = await app.CreateClient().GetFromJsonAsync<JsonElement>("/api/v1/elements/Pt/ticker");
        Assert.Equal(99_980.25m, ticker.GetProperty("availableStock").GetDecimal());
    }

    [Fact]
    public async Task WholeShelfRead_AtStartup_CopiesListedLevels_AndTheDefaultForEveryOtherElement()
    {
        // First start without the read: the migration alone gives every element a depth equal to its seeded stock.
        await using (await StartCatalogAsync())
        {
        }

        var seeded = await ReadStockAsync("Ir");
        Assert.Equal(seeded.Stock, seeded.Depth);
        Assert.NotEqual(100_000m, seeded.Stock);

        const string shelf = """
            {"defaultStockGrams":100000.0000,"items":[
              {"symbol":"RH","stockGrams":12345.6789,"reservedGrams":0.5000,"availableGrams":12345.1789,"version":3}
            ]}
            """;
        await using var app = await StartCatalogAsync(shelf);
        await BrokerSpy.UntilAsync(async () => (await ReadStockAsync("Rh")).Version == 3, Timeout, "the shelf read at startup");

        var listed = await ReadStockAsync("Rh");
        Assert.Equal((12_345.6789m, 0.5m), (listed.Stock, listed.Reserved));

        // Ir has no stock row in inventory-service, so it is at the default; its depth stays what prices were tuned for.
        var unlisted = await ReadStockAsync("Ir");
        Assert.Equal((100_000m, 0m, 0L), (unlisted.Stock, unlisted.Reserved, unlisted.Version));
        Assert.Equal(seeded.Depth, unlisted.Depth);
    }

    [Fact]
    public async Task StockCopyMigration_RunAgain_KeepsTheMarketDepth()
    {
        await using (await StartCatalogAsync())
        {
        }

        var before = await ReadStockAsync("Os");
        // The copy has replaced the seeded stock since the migration first ran.
        await ExecuteAsync("""UPDATE "ChemicalElements" SET "StockWeightGrams" = 100000, "StockVersion" = 4 WHERE "Symbol" = 'Os'""");

        // Pretend the migration never ran on this (already migrated) database: startup must still succeed.
        await ExecuteAsync("""DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" LIKE '%_InventoryStockCopy'""");
        await using (await StartCatalogAsync())
        {
        }

        var after = await ReadStockAsync("Os");
        Assert.NotEqual(100_000m, before.Depth);
        Assert.Equal(before.Depth, after.Depth);
        Assert.Equal((100_000m, 4L), (after.Stock, after.Version));
        Assert.Equal(1, await CountAsync("""SELECT count(*) FROM "__EFMigrationsHistory" WHERE "MigrationId" LIKE '%_InventoryStockCopy'"""));
    }

    /// <summary>Publishes a StockLevelsChangedEvent with one level and returns its message id.</summary>
    private async Task<Guid> PublishLevelAsync(object level)
    {
        var messageId = Guid.NewGuid();
        await BrokerSpy.PublishAsync(_containers, nameof(StockLevelsChangedEvent), new { items = new[] { level } }, messageId);
        return messageId;
    }

    /// <summary>
    /// Starts the catalogue. With <paramref name="shelfJson"/> the startup read is on and inventory-service's
    /// answer is that JSON; without it the read is off and only events change the copy.
    /// </summary>
    private async Task<WebApplicationFactory<ElementsController>> StartCatalogAsync(string? shelfJson = null)
    {
        var factory = new WebApplicationFactory<ElementsController>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("ConnectionStrings:DefaultConnection", ConnectionString);
                builder.UseSetting("PriceSimulator:Enabled", "false");
                builder.UseSetting("Inventory:BaseUrl", shelfJson is null ? "" : "http://inventory-service.test");
                IntegrationTestSettings.RabbitMqSettings(_containers)(builder);
                if (shelfJson is not null)
                {
                    builder.ConfigureTestServices(services => services
                        .AddHttpClient<IInventoryShelf, InventoryStockClient>()
                        .ConfigurePrimaryHttpMessageHandler(() => new ShelfHandler(shelfJson)));
                }
            });

        // Ready = Postgres reachable and the receive endpoints bound; publishing earlier could lose messages.
        var client = factory.CreateClient();
        await BrokerSpy.UntilAsync(async () => (await client.GetAsync("/health/ready")).IsSuccessStatusCode,
            Timeout, "catalog /health/ready");
        return factory;
    }

    private string ConnectionString => IntegrationTestSettings.BuildPostgresConnection(_containers, "element_market_db");

    private async Task<(decimal Stock, decimal Reserved, long Version, decimal Depth)> ReadStockAsync(string symbol)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT "StockWeightGrams", "ReservedWeightGrams", "StockVersion", "MarketDepthGrams"
            FROM "ChemicalElements" WHERE "Symbol" = @symbol
            """, connection);
        command.Parameters.AddWithValue("symbol", symbol);
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return (reader.GetDecimal(0), reader.GetDecimal(1), reader.GetInt64(2), reader.GetDecimal(3));
    }

    private async Task<long> CountAsync(string sql, Guid? id = null)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        if (id is not null)
        {
            command.Parameters.AddWithValue("id", id.Value);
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

    /// <summary>Stands in for inventory-service: answers GET /api/v1/stock with a fixed shelf, anything else with 404.</summary>
    private sealed class ShelfHandler : HttpMessageHandler
    {
        private readonly string _shelfJson;

        public ShelfHandler(string shelfJson) => _shelfJson = shelfJson;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var isShelfRead = request.Method == HttpMethod.Get && request.RequestUri?.AbsolutePath == "/api/v1/stock";
            var response = isShelfRead
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_shelfJson, Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
            return Task.FromResult(response);
        }
    }
}
