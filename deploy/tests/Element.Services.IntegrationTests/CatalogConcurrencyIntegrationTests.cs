using System.Net;
using System.Text;
using System.Text.Json;
using Element.Services.Element.API.Controllers;
using Element.Services.Element.Core.Application;
using Element.Services.Element.Core.Application.Ports;
using Element.Services.Element.Core.Domain;
using Element.Services.Element.Infrastructure.Persistence;
using Element.Services.IntegrationTests.Infrastructure;
using Element.Shared.Events;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Element.Services.IntegrationTests;

/// <summary>
/// The catalogue's writers against each other on real Postgres: ticks, trades and stock copies that overlap lose
/// nothing and never deadlock, a consumer that fails half way leaves nothing behind, and a crowd of visitors costs
/// the database as much as one.
/// </summary>
[Trait("Category", "Integration")]
public class CatalogConcurrencyIntegrationTests : IClassFixture<IntegrationTestContainers>
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);

    private readonly IntegrationTestContainers _containers;

    public CatalogConcurrencyIntegrationTests(IntegrationTestContainers containers)
    {
        _containers = containers;
    }

    [Fact]
    public async Task TicksTradesAndStockCopies_ThatOverlap_LoseNoUpdate_AndDoNotDeadlock()
    {
        await using var app = await StartCatalogAsync(services => services.AddSingleton<Random>(new NoNoise()));
        var (startPrice, depth) = await ReadElementAsync("Rh");
        var rhodium = ElementSymbol.Parse("Rh");
        var osmium = ElementSymbol.Parse("Os");
        const int trades = 25;
        // A tenth of the depth moves the price by 0.4%, far more than a tick without noise does.
        var grams = depth / 10;

        // Every tick writes all 118 rows; the trades and the levels hit one or two of them in the meantime.
        // The levels are applied in a random order, so most of them are older than what is already stored.
        var writers = Enumerable.Range(1, trades).SelectMany(number => new Func<IServiceProvider, Task>[]
        {
            services => services.GetRequiredService<SettleHouseTrade>()
                .ExecuteAsync(HouseTrade.ForCompletedOrder(Guid.NewGuid(), rhodium, grams)),
            services => services.GetRequiredService<CopyStockLevels>().ExecuteAsync(
                [new StockLevel(osmium, 1000m - number, 0m, number), new StockLevel(rhodium, 2000m - number, number, number)]),
            services => services.GetRequiredService<TickMarket>().ExecuteAsync(),
        }).OrderBy(_ => Random.Shared.Next()).ToList();

        await Parallel.ForEachAsync(writers, new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (write, _) =>
        {
            await using var scope = app.Services.CreateAsyncScope();
            await write(scope.ServiceProvider);
        });

        Assert.Equal(trades, await ScalarAsync<long>("""SELECT count(*) FROM "StockReservations" WHERE "ElementSymbol" = 'Rh'"""));

        // Each writer reads the clock while it holds the lock, so the history replayed by time is the order in which
        // they had their turn: every price must follow from the one before it, by a trade or by a tick.
        var price = startPrice;
        var (byTrade, byTick) = (0, 0);
        foreach (var next in await RhodiumHistoryAsync())
        {
            if (next == MarketMaker.NextLast(price, grams, depth, TradeSide.Buy))
            {
                byTrade++;
            }
            else
            {
                Assert.Equal(TickWithoutNoise(price, anchor: startPrice), next);
                byTick++;
            }

            price = next;
        }

        Assert.Equal((trades, trades), (byTrade, byTick));
        Assert.Equal(price, (await ReadElementAsync("Rh")).Price);

        // The newest level won, however the 25 of them were ordered.
        Assert.Equal((2000m - trades, trades, (long)trades), await ReadStockAsync("Rh"));
        Assert.Equal((1000m - trades, 0m, (long)trades), await ReadStockAsync("Os"));
    }

    [Fact]
    public async Task ALevelAnnouncedWhileTheShelfIsBeingRead_IsNotUndoneByTheOlderRead()
    {
        var inventory = new SlowShelf("""{"defaultStockGrams":100000,"items":[{"symbol":"RU","stockGrams":50,"reservedGrams":0,"version":7}]}""");
        await using var app = await StartCatalogAsync(services => services.AddSingleton<IInventoryShelf>(inventory).AddScoped<CopyStockShelf>());
        await using var scope = app.Services.CreateAsyncScope();

        var copyingTheShelf = scope.ServiceProvider.GetRequiredService<CopyStockShelf>().ExecuteAsync();
        await inventory.WasAsked.WaitAsync(Timeout);
        await using (var other = app.Services.CreateAsyncScope())
        {
            // This would wait forever if the shelf were read inside the transaction that locks the elements.
            await other.ServiceProvider.GetRequiredService<CopyStockLevels>()
                .ExecuteAsync([new StockLevel(ElementSymbol.Parse("Ru"), 48m, 1m, version: 8)]).WaitAsync(Timeout);
        }

        inventory.Answer();
        await copyingTheShelf.WaitAsync(Timeout);

        Assert.Equal((48m, 1m, 8L), await ReadStockAsync("Ru"));
    }

    [Fact]
    public async Task AConsumerThatFailsHalfWay_LeavesNothingBehind_AndTheRetrySettlesTheOrderOnce()
    {
        var failure = new FailedSave();
        await using var app = await StartCatalogAsync(services => services.AddDbContext<ElementDbContext>(options => options.AddInterceptors(failure)));
        await using var spy = await BrokerSpy.ListenAsync(_containers, nameof(ElementPricesChangedEvent));
        // The other tests of this class write to the same outbox; their messages go first.
        await BrokerSpy.UntilAsync(async () => await ScalarAsync<long>("""SELECT count(*) FROM "OutboxMessage" """) == 0, Timeout, "an empty outbox");
        await spy.DrainAsync();
        var (startPrice, depth) = await ReadElementAsync("Ir");
        const string historyLength = """SELECT count(*) FROM "PriceHistories" WHERE "ElementSymbol" = 'Ir'""";
        var historyBefore = await ScalarAsync<long>(historyLength);
        var movedPrice = MarketMaker.NextLast(startPrice, 500m, depth, TradeSide.Buy);
        Assert.NotEqual(startPrice, movedPrice);
        var orderId = Guid.NewGuid();
        // The marker is written last: when it is refused, price, history and message are already in the transaction.
        await ExecuteAsync("""ALTER TABLE "StockReservations" ADD CONSTRAINT "CK_Test_NoIridium" CHECK ("ElementSymbol" <> 'Ir') NOT VALID""");

        await BrokerSpy.PublishAsync(_containers, nameof(OrderCompletedEvent), new { orderId, elementSymbol = "IR", quantity = 500m }, Guid.NewGuid());
        await failure.Happened.WaitAsync(Timeout);
        // Retries come five seconds apart, so what is seen now is what the first attempt left.
        await Task.Delay(TimeSpan.FromSeconds(2));

        Assert.Equal(startPrice, (await ReadElementAsync("Ir")).Price);
        Assert.Equal(historyBefore, await ScalarAsync<long>(historyLength));
        Assert.Equal(0L, await ScalarAsync<long>("""SELECT count(*) FROM "OutboxMessage" """));
        // MassTransit notes an incoming message first, on its own; what counts is that it is not marked as consumed.
        Assert.Equal(0L, await ScalarAsync<long>("""SELECT count(*) FROM "InboxState" WHERE "Consumed" IS NOT NULL"""));
        Assert.Empty(await spy.DrainAsync());

        // The cause is gone before the last retry.
        await ExecuteAsync("""ALTER TABLE "StockReservations" DROP CONSTRAINT "CK_Test_NoIridium" """);
        var events = new List<JsonElement>();
        await BrokerSpy.UntilAsync(async () =>
        {
            events.AddRange(await spy.DrainAsync());
            return events.Count >= 1;
        }, Timeout, "the price event of the retry");

        Assert.Equal(movedPrice, (await ReadElementAsync("Ir")).Price);
        Assert.Equal(historyBefore + 1, await ScalarAsync<long>(historyLength));
        Assert.Single(events);
    }

    [Fact]
    public async Task AnElement_CannotBeLockedOutsideATransaction()
    {
        await using var app = await StartCatalogAsync();
        await using var scope = app.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IElementStore>();

        // Postgres would accept it and release the lock at once, and the caller would overwrite somebody's price.
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.LockAsync(ElementSymbol.Parse("Au"), CancellationToken.None));
    }

    [Theory]
    [InlineData("/api/v1/market/board")]
    [InlineData("/api/v1/elements?pageSize=1")]
    [InlineData("/api/v1/elements/w/ticker")]
    [InlineData("/api/v1/categories/noble-gas/elements")]
    public async Task ACrowdArrivingAtOnce_IsAnswered_ForAtMostAFewQueries(string path)
    {
        var queries = new QueryCounter();
        var clock = new StoppedClock();
        await using var app = await StartCatalogAsync(services => services
            .AddSingleton<TimeProvider>(clock)
            .AddDbContext<ElementDbContext>(options => options.AddInterceptors(queries)));
        using var client = app.CreateClient();
        // Everything has been read once and is now too old, so the crowd arrives at the moment of expiry.
        await client.GetAsync(path);
        clock.Advance(TimeSpan.FromHours(2));
        queries.Reset();

        // More than the 100 connections the server has for everybody.
        const int crowd = 300;
        var answers = await Task.WhenAll(Enumerable.Range(0, crowd).Select(_ => client.GetAsync(path)));

        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.OK, answer.StatusCode));
        // The ticker reads its own row live, which is one query each; everything else is shared by the whole crowd.
        var perVisitor = path.EndsWith("/ticker") ? crowd : 0;
        Assert.InRange(queries.Count - perVisitor, 0, 4);
    }

    private static decimal TickWithoutNoise(decimal price, decimal anchor) =>
        new Services.Element.Core.Entities.ChemicalElement { Symbol = "Rh", PricePerGram = price }.Drift(anchor, noise: 0, DateTime.UtcNow)!.Price;

    private async Task<List<decimal>> RhodiumHistoryAsync()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""SELECT "Price" FROM "PriceHistories" WHERE "ElementSymbol" = 'Rh' ORDER BY "Timestamp" """, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var prices = new List<decimal>();
        while (await reader.ReadAsync())
        {
            prices.Add(reader.GetDecimal(0));
        }

        return prices;
    }

    private async Task<WebApplicationFactory<ElementsController>> StartCatalogAsync(Action<IServiceCollection>? configure = null)
    {
        var factory = new WebApplicationFactory<ElementsController>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:DefaultConnection", ConnectionString);
            builder.UseSetting("PriceSimulator:Enabled", "false");
            builder.UseSetting("Inventory:BaseUrl", "");
            IntegrationTestSettings.RabbitMqSettings(_containers)(builder);
            if (configure is not null)
            {
                builder.ConfigureTestServices(configure);
            }
        });
        var client = factory.CreateClient();
        await BrokerSpy.UntilAsync(async () => (await client.GetAsync("/health/ready")).IsSuccessStatusCode, Timeout, "catalog /health/ready");
        return factory;
    }

    private string ConnectionString => IntegrationTestSettings.BuildPostgresConnection(_containers, "element_market_db");

    private async Task<(decimal Price, decimal Depth)> ReadElementAsync(string symbol) =>
        (await ScalarAsync<decimal>($"""SELECT "PricePerGram" FROM "ChemicalElements" WHERE "Symbol" = '{symbol}'"""),
            await ScalarAsync<decimal>($"""SELECT "MarketDepthGrams" FROM "ChemicalElements" WHERE "Symbol" = '{symbol}'"""));

    private async Task<(decimal Stock, decimal Reserved, long Version)> ReadStockAsync(string symbol) =>
        (await ScalarAsync<decimal>($"""SELECT "StockWeightGrams" FROM "ChemicalElements" WHERE "Symbol" = '{symbol}'"""),
            await ScalarAsync<decimal>($"""SELECT "ReservedWeightGrams" FROM "ChemicalElements" WHERE "Symbol" = '{symbol}'"""),
            await ScalarAsync<long>($"""SELECT "StockVersion" FROM "ChemicalElements" WHERE "Symbol" = '{symbol}'"""));

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>A clock that only moves when told, so nothing expires while a slow machine is still answering.</summary>
    private sealed class StoppedClock : TimeProvider
    {
        private readonly DateTimeOffset _start = DateTimeOffset.UtcNow;
        private TimeSpan _passed;

        public void Advance(TimeSpan time) => _passed += time;

        public override DateTimeOffset GetUtcNow() => _start + _passed;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _passed.Ticks;
    }

    /// <summary>Makes every tick a tick without noise.</summary>
    private sealed class NoNoise : Random
    {
        public override double NextDouble() => 0.5;
    }

    /// <summary>Tells when a save was refused by the database.</summary>
    private sealed class FailedSave : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _happened = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Happened => _happened.Task;

        public override Task SaveChangesFailedAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            _happened.TrySetResult();
            return Task.CompletedTask;
        }
    }

    /// <summary>Counts the commands Entity Framework sends.</summary>
    private sealed class QueryCounter : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Reset() => Volatile.Write(ref _count, 0);

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command,
            Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            // MassTransit's delivery service polls the outbox tables on its own.
            if (!command.CommandText.Contains("Outbox", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _count);
            }

            return ValueTask.FromResult(result);
        }
    }

    /// <summary>inventory-service that has been asked for its shelf but does not answer until told.</summary>
    private sealed class SlowShelf(string json) : IInventoryShelf
    {
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task WasAsked => _asked.Task;

        public void Answer() => _answer.SetResult();

        public async Task<StockShelf> ReadAsync(CancellationToken ct)
        {
            // What it will answer is what the shelf looked like when it was asked.
            using var http = new HttpClient(new FixedAnswer(json)) { BaseAddress = new Uri("http://inventory-service.test/") };
            var shelf = await new Services.Element.Infrastructure.Inventory.InventoryStockClient(http).ReadAsync(ct);
            _asked.SetResult();
            await _answer.Task.WaitAsync(ct);
            return shelf;
        }

        private sealed class FixedAnswer(string body) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
