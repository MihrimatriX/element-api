using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Element.Services.Element.API.Controllers;
using Element.Services.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace Element.Services.IntegrationTests;

/// <summary>
/// A database that hangs instead of failing. A lock that nobody gives back stands for it: the queries reach Postgres
/// and never get an answer. The visitors keep the list from a moment ago for a minute, the stuck queries are cancelled
/// on the server, and the first answer after the outage ends it. Orders, sales and stock levels wait in their queues.
/// </summary>
[Trait("Category", "Integration")]
public class CatalogOutageIntegrationTests : IClassFixture<IntegrationTestContainers>
{
    private const string CountStuckQueries =
        """SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query LIKE '%ChemicalElements%' AND pid <> pg_backend_pid()""";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly IntegrationTestContainers _containers;

    public CatalogOutageIntegrationTests(IntegrationTestContainers containers)
    {
        _containers = containers;
    }

    [Fact]
    public async Task ADatabaseThatHangs_CostsTheVisitorsASecond_AndAfterAMinuteTheyAreToldTheTruth()
    {
        var clock = new MovedClock();
        await using var app = await StartCatalogAsync(clock);
        using var client = app.CreateClient();
        string[] paths = ["/api/v1/elements?pageSize=1", "/api/v1/market/board", "/api/v1/statistics"];
        var before = await Task.WhenAll(paths.Select(client.GetStringAsync));

        await using (await HangAsync())
        {
            clock.Advance(TimeSpan.FromSeconds(10)); // everything is too old now
            var visitors = await Task.WhenAll(Enumerable.Range(0, 60).Select(number => TimedAsync(client, paths[number % paths.Length])));

            Assert.All(visitors, visitor => Assert.Equal(HttpStatusCode.OK, visitor.Status));
            Assert.All(visitors, visitor => Assert.Equal(before[Array.IndexOf(paths, visitor.Path)], visitor.Body));
            Assert.All(visitors, visitor => Assert.InRange(visitor.Took, TimeSpan.Zero, TimeSpan.FromSeconds(4)));
            // One query for all of them. It is given up after five seconds, on the server too; the driver by itself
            // would take thirty.
            Assert.InRange(await ScalarAsync(CountStuckQueries), 1, 2);
            await BrokerSpy.UntilAsync(async () => await ScalarAsync(CountStuckQueries) == 0, TimeSpan.FromSeconds(15), "the end of the stuck query");

            clock.Advance(TimeSpan.FromMinutes(1));
            var late = await TimedAsync(client, paths[1]);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, late.Status);
            Assert.InRange(late.Took, TimeSpan.Zero, TimeSpan.FromSeconds(12));
        }

        await ExecuteAsync("""UPDATE "ChemicalElements" SET "PricePerGram" = 12.5 WHERE "Symbol" = 'H'""");
        await BrokerSpy.UntilAsync(async () =>
        {
            var board = await client.GetAsync(paths[1]);
            if (!board.IsSuccessStatusCode)
            {
                return false;
            }

            using var rows = JsonDocument.Parse(await board.Content.ReadAsStringAsync());
            return rows.RootElement[0].GetProperty("last").GetDecimal() == 12.5m;
        }, Timeout, "the new price on the board");
    }

    [Fact]
    public async Task ADatabaseThatDoesNotAnswer_DelaysOrdersSalesAndStockLevels_AndParksNone()
    {
        await DeleteQueueAsync("StockLevelsChanged_error"); // the other test leaves a message there
        await using var app = await StartCatalogAsync(TimeProvider.System, commandTimeout: 1);
        var (orderId, saleId) = (Guid.NewGuid(), Guid.NewGuid());

        await using (await HangAsync())
        {
            await PublishAsync("OrderCompletedEvent", new { orderId, elementSymbol = "Au", quantity = 2m }, Guid.NewGuid());
            await PublishAsync("ElementSoldEvent", new { elementSymbol = "Ag", grams = 3m, customerId = Guid.NewGuid() }, saleId);
            await PublishAsync("StockLevelsChangedEvent", new { items = new[] { new { symbol = "Cu", stockGrams = 5m, reservedGrams = 0m, version = 7L } } }, Guid.NewGuid());
            // Longer than all the tries of one delivery: four of a second, five seconds apart.
            await Task.Delay(TimeSpan.FromSeconds(27));
            Assert.Equal(0u, await ParkedAsync("OrderCompleted") + await ParkedAsync("ElementSold") + await ParkedAsync("StockLevelsChanged"));
        }

        await BrokerSpy.UntilAsync(async () => await ScalarAsync($"""
            SELECT (SELECT count(*) FROM "StockReservations" WHERE ("OrderId", "Status") IN (('{orderId}', 'Priced'), ('{saleId}', 'SoldPriced')))
                 + (SELECT count(*) FROM "ChemicalElements" WHERE "Symbol" = 'Cu' AND "StockWeightGrams" = 5 AND "StockVersion" = 7)
            """) == 3, Timeout, "the order, the sale and the level handled after the outage");
        Assert.Equal(0u, await ParkedAsync("OrderCompleted") + await ParkedAsync("ElementSold") + await ParkedAsync("StockLevelsChanged"));
    }

    [Fact]
    public async Task AStockLevelThatCannotExist_IsParkedAtOnce()
    {
        await DeleteQueueAsync("StockLevelsChanged_error");
        await using var app = await StartCatalogAsync(TimeProvider.System);
        var waited = Stopwatch.StartNew();

        await PublishAsync("StockLevelsChangedEvent", new { items = new[] { new { symbol = "Zn", stockGrams = -1m, reservedGrams = 0m, version = 1L } } }, Guid.NewGuid());

        await BrokerSpy.UntilAsync(async () => await ParkedAsync("StockLevelsChanged") == 1, Timeout, "the level parked");
        Assert.InRange(waited.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(4)); // the first retry would come after 5
    }

    private Task PublishAsync(string type, object message, Guid messageId) => BrokerSpy.PublishAsync(_containers, type, message, messageId);

    /// <summary>Messages this queue has given up on; none when that never happened.</summary>
    private async Task<uint> ParkedAsync(string queue)
    {
        await using var connection = await ConnectToBrokerAsync();
        await using var channel = await connection.CreateChannelAsync();
        try
        {
            return (await channel.QueueDeclarePassiveAsync(queue + "_error")).MessageCount;
        }
        catch (OperationInterruptedException)
        {
            return 0;
        }
    }

    private async Task DeleteQueueAsync(string queue)
    {
        await using var connection = await ConnectToBrokerAsync();
        await using var channel = await connection.CreateChannelAsync();
        await channel.QueueDeleteAsync(queue);
    }

    private Task<IConnection> ConnectToBrokerAsync() =>
        new ConnectionFactory { HostName = _containers.RabbitHost, Port = _containers.RabbitPort, UserName = "guest", Password = "guest" }.CreateConnectionAsync();

    private static async Task<(string Path, HttpStatusCode Status, string Body, TimeSpan Took)> TimedAsync(HttpClient client, string path)
    {
        var watch = Stopwatch.StartNew();
        using var answer = await client.GetAsync(path);
        return (path, answer.StatusCode, await answer.Content.ReadAsStringAsync(), watch.Elapsed);
    }

    /// <summary>Makes every query on the element table wait until the result is disposed.</summary>
    private async Task<IAsyncDisposable> HangAsync()
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""BEGIN; LOCK TABLE "ChemicalElements" IN ACCESS EXCLUSIVE MODE""", connection);
        await command.ExecuteNonQueryAsync();
        return connection;
    }

    private async Task<WebApplicationFactory<ElementsController>> StartCatalogAsync(TimeProvider clock, int commandTimeout = 30)
    {
        var app = new WebApplicationFactory<ElementsController>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:DefaultConnection", $"{ConnectionString};Command Timeout={commandTimeout}");
            builder.UseSetting("PriceSimulator:Enabled", "false");
            builder.UseSetting("Inventory:BaseUrl", "");
            IntegrationTestSettings.RabbitMqSettings(_containers)(builder);
            builder.ConfigureTestServices(services => services.AddSingleton(clock));
        });
        using var client = app.CreateClient();
        // Until its queues exist, the broker drops what is published.
        await BrokerSpy.UntilAsync(async () => (await client.GetAsync("/health/ready")).IsSuccessStatusCode, Timeout, "catalog /health/ready");
        return app;
    }

    private string ConnectionString => IntegrationTestSettings.BuildPostgresConnection(_containers, "element_market_db");

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<long> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>The real clock, which a test can also move forward.</summary>
    private sealed class MovedClock : TimeProvider
    {
        private long _moved;

        public void Advance(TimeSpan time) => Interlocked.Add(ref _moved, time.Ticks);

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + TimeSpan.FromTicks(Volatile.Read(ref _moved));

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => GetUtcNow().UtcTicks;
    }
}
