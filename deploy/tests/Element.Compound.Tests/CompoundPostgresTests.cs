using System.Net;
using System.Text.RegularExpressions;
using Element.Services.Compound.API.Controllers;
using Element.Services.Compound.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Element.Compound.Tests;

/// <summary>One Postgres server for the tests of this class; each test that needs an empty database makes its own.</summary>
public sealed class CompoundPostgres : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:16-alpine").Build();

    public string ConnectionString(string database) =>
        new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = database }.ConnectionString;

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}

/// <summary>
/// compound-service on a real database: the public v1 contract as the text a client receives, the start on an empty
/// database (also of two replicas at once) and the rules the database keeps.
/// </summary>
[Trait("Category", "Integration")]
public class CompoundPostgresTests : IClassFixture<CompoundPostgres>
{
    private readonly CompoundPostgres _postgres;

    public CompoundPostgresTests(CompoundPostgres postgres) => _postgres = postgres;

    [Fact]
    public async Task Compound_IsTheSameTextAsBefore()
    {
        await using var app = Start("contract");
        using var client = app.CreateClient();

        Assert.Equal(
            """{"id":"ID","slug":"aucl3","formula":"AuCl3","name":"Gold(III) chloride","nameTr":"Altın(III) klorür","kind":"compound","elementSymbol":"Au","gramsPerUnit":1.0000,"priceMult":1.4500,"summary":"Laboratuvar tuzu. Simülasyon numune.","imageUrl":null,"properties":{"molecularFormula":"AuCl3","molecularWeight":303.32,"molecularWeightUnit":"g/mol","iupacName":"trichlorogold","inchiKey":"RJHLTVSLYWWTEF-UHFFFAOYSA-K","pubChemId":26030,"sourceUrl":"https://pubchem.ncbi.nlm.nih.gov/compound/26030","retrievedAt":"2026-09-04"},"priceSource":"simulation","currency":"KREDI"}""",
            await BodyAsync(client, "/api/v1/compounds/AUCL3"));
        Assert.StartsWith(
            """{"info":{"count":3,"pages":2,"next":"http://localhost/api/v1/compounds?element=au&page=2&pageSize=2","prev":null},"results":[{"id":"ID","slug":"aucl3",""",
            await BodyAsync(client, "/api/v1/compounds?element=au&pageSize=2"));
        Assert.StartsWith("""[{"id":"ID","slug":"aucl3",""", await BodyAsync(client, "/api/v1/elements/AU/compounds"));
    }

    [Theory]
    [InlineData("/api/v1/compounds", 200)]
    [InlineData("/api/v1/compounds/nope", 404)]
    [InlineData("/api/v1/elements/xx/compounds", 200)]
    [InlineData("/api/v1/compounds?q=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", 400)]
    public async Task StatusAndCacheHeader_AreTheSameAsBefore(string path, int status)
    {
        await using var app = Start("contract");
        using var client = app.CreateClient();

        var response = await client.GetAsync(path);

        Assert.Equal((HttpStatusCode)status, response.StatusCode);
        Assert.Equal("public, max-age=300", response.Headers.CacheControl?.ToString());
        Assert.Equal(status == 200 ? "application/json" : "application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    // Postgres refuses a NUL character; the caller must not see that as a broken server.
    [InlineData("/api/v1/compounds?q=%00")]
    [InlineData("/api/v1/compounds?q=%EF%BF%BE")] // U+FFFE, which string.Normalize refuses
    [InlineData("/api/v1/compounds?element=%00")]
    [InlineData("/api/v1/compounds?kind=%00")]
    public async Task TextNoCompoundCanHave_FindsNothing(string path)
    {
        await using var app = Start("contract");
        using var client = app.CreateClient();

        Assert.StartsWith("""{"info":{"count":0,"pages":1,""", await client.GetStringAsync(path));
    }

    [Theory]
    [InlineData("iyot")]
    [InlineData("%C4%B0yot")] // İyot
    [InlineData("IYOT")]
    public async Task Search_FindsATurkishName_HoweverItIsTyped(string typed)
    {
        await using var app = Start("contract");
        using var client = app.CreateClient();

        Assert.Contains("elemental-i", await client.GetStringAsync($"/api/v1/compounds?q={typed}"));
    }

    [Fact]
    public async Task ADatabaseThatHangs_IsNotNoticedByTheVisitors()
    {
        var clock = new MovedClock();
        await using var app = Start("outage", clock);
        using var client = app.CreateClient();
        var before = await client.GetStringAsync("/api/v1/compounds");

        await using (await HangAsync("outage"))
        {
            clock.Advance(TimeSpan.FromMinutes(1)); // the list is read again now
            // Visitors who give up after a second, one after the other: none of them may be needed for the read to end.
            for (var visitor = 0; visitor < 5; visitor++)
            {
                using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                Assert.Equal(before, await client.GetStringAsync("/api/v1/compounds", patience.Token));
            }

            Assert.Equal(1L, await ScalarAsync("outage", CountStuckQueries));
            await UntilAsync(async () => await ScalarAsync("outage", CountStuckQueries) is 0L, "the end of the stuck query after five seconds");
        }

        await ExecuteAsync("outage", """DELETE FROM "Compounds" WHERE "Slug" = 'aucl3'""");
        clock.Advance(TimeSpan.FromSeconds(10));
        await UntilAsync(async () => (await client.GetAsync("/api/v1/compounds/aucl3")).StatusCode == HttpStatusCode.NotFound, "the new list");
    }

    [Fact]
    public async Task TheFirstVisitor_NeedsNoDatabase_BecauseTheStartHasReadTheList()
    {
        await using var app = Start("outage");
        using var client = app.CreateClient();

        await using (await HangAsync("outage"))
        {
            using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            Assert.Contains("elemental-au", await client.GetStringAsync("/api/v1/compounds/elemental-au", patience.Token));
        }
    }

    [Fact]
    public async Task WithoutAnEarlierList_ADatabaseThatHangs_IsReportedAfterFiveSeconds()
    {
        await using var app = Start("outage");
        app.CreateClient().Dispose();
        var snapshot = new CompoundSnapshot(app.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, NullLogger<CompoundSnapshot>.Instance);

        await using (await HangAsync("outage"))
        {
            await Assert.ThrowsAsync<TimeoutException>(() => snapshot.AllAsync(default)).WaitAsync(TimeSpan.FromSeconds(12));
        }

        Assert.NotEmpty(await snapshot.AllAsync(default));
    }

    [Fact]
    public async Task ReplicasThatStartTogetherOnAnEmptyDatabase_FillItOnce()
    {
        await using var first = Start("replicas");
        first.CreateClient().Dispose();
        await ExecuteAsync("replicas", """TRUNCATE "Compounds" """);

        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() =>
            CompoundSeeder.EnsureSeededAsync(first.Services, first.Services.GetRequiredService<IHostEnvironment>()))));

        Assert.Equal(187L, await ScalarAsync("replicas", """SELECT count(*) FROM "Compounds" """));
    }

    [Fact]
    public async Task TheRulesMigration_BehindALongReader_LetsTheOtherReadersThrough_AndEndsWhenTheReaderDoes()
    {
        await using (var app = Start("migration"))
        {
            app.CreateClient().Dispose();
        }

        await ExecuteAsync("migration", """
            DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" LIKE '%_CompoundRules';
            ALTER TABLE "Compounds" DROP CONSTRAINT "CK_Compounds_Kind";
            """);

        // A report or a backup that reads the products and stays in its transaction for a long time.
        await using var longReader = new NpgsqlConnection(_postgres.ConnectionString("migration"));
        await longReader.OpenAsync();
        await using (var read = new NpgsqlCommand("""BEGIN; SELECT count(*) FROM "Compounds" """, longReader))
        {
            await read.ExecuteScalarAsync();
        }

        await using var newReplica = Start("migration");
        var starting = Task.Run(() => newReplica.CreateClient().Dispose());
        await UntilAsync(
            async () => await ScalarAsync("migration", """SELECT count(*) FROM pg_locks WHERE NOT granted AND relation = '"Compounds"'::regclass""") is > 0L,
            "the migration to wait for the long reader");

        // Postgres queues every later reader behind the waiting ALTER TABLE: this is an older replica reading its list.
        await ExecuteAsync("migration", """SET statement_timeout = '6s'; SELECT count(*) FROM "Compounds" """);
        Assert.False(starting.IsCompleted, "the new replica waits and tries again; it does not give up");

        await longReader.CloseAsync();
        await starting.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(1L, await ScalarAsync("migration", """SELECT count(*) FROM pg_constraint WHERE conname = 'CK_Compounds_Kind'"""));
    }

    [Theory]
    [InlineData("""UPDATE "Compounds" SET "GramsPerUnit" = 0""")]
    [InlineData("""UPDATE "Compounds" SET "PriceMult" = -1""")]
    [InlineData("""UPDATE "Compounds" SET "Kind" = 'alloy'""")]
    public async Task ARowThatBreaksARule_IsRefused(string sql)
    {
        await using var app = Start("rules");
        app.CreateClient().Dispose();

        var refused = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync("rules", sql));

        Assert.Equal(PostgresErrorCodes.CheckViolation, refused.SqlState);
    }

    private WebApplicationFactory<CompoundsController> Start(string database, TimeProvider? clock = null) =>
        new WebApplicationFactory<CompoundsController>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:DefaultConnection", _postgres.ConnectionString(database));
            builder.ConfigureTestServices(services => services.AddSingleton(clock ?? TimeProvider.System));
        });

    private const string CountStuckQueries =
        """SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query LIKE '%FROM "Compounds"%' AND pid <> pg_backend_pid()""";

    /// <summary>Makes every query on the product table wait until the result is disposed: it hangs, it does not fail.</summary>
    private async Task<IAsyncDisposable> HangAsync(string database)
    {
        var connection = new NpgsqlConnection(_postgres.ConnectionString(database));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""BEGIN; LOCK TABLE "Compounds" IN ACCESS EXCLUSIVE MODE""", connection);
        await command.ExecuteNonQueryAsync();
        return connection;
    }

    private static async Task UntilAsync(Func<Task<bool>> condition, string what)
    {
        for (var waited = 0; !await condition(); waited++)
        {
            Assert.True(waited < 200, $"Waited 20 s for {what}.");
            await Task.Delay(100);
        }
    }

    /// <summary>The body as text, with the random row ids replaced by "ID".</summary>
    private static async Task<string> BodyAsync(HttpClient client, string path) =>
        Regex.Replace(await client.GetStringAsync(path), "\"id\":\"[^\"]+\"", "\"id\":\"ID\"");

    private async Task ExecuteAsync(string database, string sql)
    {
        await using var connection = new NpgsqlConnection(_postgres.ConnectionString(database));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<object?> ScalarAsync(string database, string sql)
    {
        await using var connection = new NpgsqlConnection(_postgres.ConnectionString(database));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    /// <summary>The real clock, which a test can also move forward.</summary>
    private sealed class MovedClock : TimeProvider
    {
        private long _moved;

        public void Advance(TimeSpan time) => Interlocked.Add(ref _moved, time.Ticks);

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + TimeSpan.FromTicks(Volatile.Read(ref _moved));
    }
}
