using Element.Services.Element.API.Controllers;
using Element.Services.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;

namespace Element.Services.IntegrationTests;

/// <summary>
/// What the catalogue's database itself guarantees, on real Postgres: rows that break a rule of the price or of the
/// stock copy are refused whoever writes them, the ticker's volume has an index, and the migration that adds both
/// also works on a database that already holds broken rows.
/// </summary>
[Trait("Category", "Integration")]
public class CatalogDatabaseRulesIntegrationTests : IClassFixture<IntegrationTestContainers>
{
    private readonly IntegrationTestContainers _containers;

    public CatalogDatabaseRulesIntegrationTests(IntegrationTestContainers containers)
    {
        _containers = containers;
    }

    [Theory]
    [InlineData("""UPDATE "ChemicalElements" SET "PricePerGram" = 0 WHERE "Symbol" = 'Fe'""")]
    [InlineData("""UPDATE "ChemicalElements" SET "StockWeightGrams" = -1 WHERE "Symbol" = 'Fe'""")]
    [InlineData("""UPDATE "ChemicalElements" SET "ReservedWeightGrams" = -1 WHERE "Symbol" = 'Fe'""")]
    [InlineData("""UPDATE "ChemicalElements" SET "StockVersion" = -1 WHERE "Symbol" = 'Fe'""")]
    [InlineData("""UPDATE "ChemicalElements" SET "MarketDepthGrams" = -1 WHERE "Symbol" = 'Fe'""")]
    [InlineData("""INSERT INTO "PriceHistories" ("Id", "ElementSymbol", "Price", "Timestamp") VALUES (gen_random_uuid(), 'Fe', 0, now())""")]
    [InlineData("""INSERT INTO "StockReservations" ("OrderId", "ElementSymbol", "Quantity", "Status", "CreatedAt") VALUES (gen_random_uuid(), 'Fe', 0, 'Priced', now())""")]
    public async Task ARowThatBreaksARule_IsRefused(string sql)
    {
        await MigrateAsync();

        var refused = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(sql));

        Assert.Equal(PostgresErrorCodes.CheckViolation, refused.SqlState);
    }

    [Fact]
    public async Task RulesMigration_OnADatabaseWithBrokenRows_RepairsTheCopy_AndKeepsTheOldHistory()
    {
        await MigrateAsync();
        // The database as an older version could have left it: the rules are not there yet and two rows break them.
        await ExecuteAsync("""
            DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" LIKE '%_PriceAndStockRules';
            ALTER TABLE "ChemicalElements" DROP CONSTRAINT "CK_ChemicalElements_StockCopy_NotNegative";
            ALTER TABLE "ChemicalElements" DROP CONSTRAINT "CK_ChemicalElements_MarketDepthGrams_NotNegative";
            ALTER TABLE "PriceHistories" DROP CONSTRAINT "CK_PriceHistories_Price_Positive";
            UPDATE "ChemicalElements" SET "StockWeightGrams" = -5, "ReservedWeightGrams" = -2 WHERE "Symbol" = 'Co';
            INSERT INTO "PriceHistories" ("Id", "ElementSymbol", "Price", "Timestamp") VALUES (gen_random_uuid(), 'Co', 0, now());
            """);

        await MigrateAsync();

        // The element can be written again (a price tick writes every row), and the old history point is still there.
        await ExecuteAsync("""UPDATE "ChemicalElements" SET "PricePerGram" = 2 WHERE "Symbol" = 'Co'""");
        Assert.Equal(1L, await ScalarAsync("""SELECT count(*) FROM "ChemicalElements" WHERE "Symbol" = 'Co' AND "StockWeightGrams" = 0 AND "ReservedWeightGrams" = 0"""));
        Assert.Equal(1L, await ScalarAsync("""SELECT count(*) FROM "PriceHistories" WHERE "ElementSymbol" = 'Co' AND "Price" = 0"""));
    }

    [Fact]
    public async Task RulesMigration_BehindALongReader_LetsTheOtherReadersThrough_AndEndsWhenTheReaderDoes()
    {
        await MigrateAsync();
        await ExecuteAsync("""
            DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" LIKE '%_PriceAndStockRules';
            ALTER TABLE "ChemicalElements" DROP CONSTRAINT "CK_ChemicalElements_StockCopy_NotNegative";
            """);

        // A report or a backup that reads the elements and stays in its transaction for a long time.
        await using var longReader = new NpgsqlConnection(ConnectionString);
        await longReader.OpenAsync();
        await using (var read = new NpgsqlCommand("""BEGIN; SELECT count(*) FROM "ChemicalElements" """, longReader))
        {
            await read.ExecuteScalarAsync();
        }

        var newReplica = Task.Run(MigrateAsync);
        await BrokerSpy.UntilAsync(
            async () => await ScalarAsync("""SELECT count(*) FROM pg_locks WHERE NOT granted AND relation = '"ChemicalElements"'::regclass""") is > 0L,
            TimeSpan.FromSeconds(60), "the migration to wait for the long reader");

        // Postgres queues every later reader behind the waiting ALTER TABLE: this is the ticker of an older replica.
        await ExecuteAsync("""SET statement_timeout = '6s'; SELECT "PricePerGram" FROM "ChemicalElements" WHERE "Symbol" = 'Au'""");
        Assert.False(newReplica.IsCompleted, "the new replica waits and tries again; it does not give up");

        await longReader.CloseAsync();
        await newReplica.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(1L, await ScalarAsync("""SELECT count(*) FROM pg_constraint WHERE conname = 'CK_ChemicalElements_StockCopy_NotNegative'"""));
    }

    [Fact]
    public async Task TickerVolume_ReadsAnIndex_NotEveryTradeEverMade()
    {
        await MigrateAsync();
        await ExecuteAsync("""
            INSERT INTO "StockReservations" ("OrderId", "ElementSymbol", "Quantity", "Status", "CreatedAt")
            SELECT gen_random_uuid(), (ARRAY['H','He','Li','Be','B'])[1 + n % 5], 1, 'Priced', now() - n * interval '1 minute' FROM generate_series(1, 20000) AS n;
            ANALYZE "StockReservations";
            """);

        var plan = await PlanAsync("""
            EXPLAIN SELECT sum("Quantity") FROM "StockReservations"
            WHERE lower("ElementSymbol") = 'h' AND "Status" IN ('Priced', 'SoldPriced', 'Fulfilled') AND "CreatedAt" >= now() - interval '24 hours'
            """);

        Assert.Contains("IX_StockReservations_lower_ElementSymbol_CreatedAt", plan);
    }

    /// <summary>Starts the service once, which applies its migrations, and stops it.</summary>
    private async Task MigrateAsync()
    {
        await using var app = new WebApplicationFactory<ElementsController>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:DefaultConnection", ConnectionString);
            builder.UseSetting("PriceSimulator:Enabled", "false");
            builder.UseSetting("Inventory:BaseUrl", "");
            IntegrationTestSettings.RabbitMqSettings(_containers)(builder);
        });
        using var client = app.CreateClient();
        (await client.GetAsync("/api/v1")).EnsureSuccessStatusCode();
    }

    private string ConnectionString => IntegrationTestSettings.BuildPostgresConnection(_containers, "element_market_db");

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<object?> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    private async Task<string> PlanAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var lines = new List<string>();
        while (await reader.ReadAsync())
        {
            lines.Add(reader.GetString(0));
        }

        return string.Join('\n', lines);
    }
}
