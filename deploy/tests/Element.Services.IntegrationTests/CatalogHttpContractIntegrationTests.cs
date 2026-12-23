using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Element.Services.Element.API.Controllers;
using Element.Services.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;

namespace Element.Services.IntegrationTests;

/// <summary>
/// The public v1 contract of catalog-service, pinned as the text a client receives: field names, their order,
/// decimal places, defaults, status codes and cache headers. Recorded from the service before its use cases were
/// moved out of the controllers. A red test here means a client can notice the change.
/// </summary>
[Trait("Category", "Integration")]
public class CatalogHttpContractIntegrationTests : IClassFixture<IntegrationTestContainers>, IAsyncLifetime
{
    private const string Gold = """
        {"id":"0a2b56e4-4a4b-4b13-b5bb-76226f3cbca1","symbol":"Au","name":"Gold","atomicNumber":79,"atomicMass":196.96657,"category":"transition metal","phase":"Solid","color":null,"units":{"atomicMass":"u","density":"g/cm3","meltingPoint":"K","boilingPoint":"K","quantity":"g","electronegativity":"Pauling"},"dataNote":"Reference data; some superheavy-element values are predictions. Market prices and stock are simulated.","sourceUrl":"https://pubchem.ncbi.nlm.nih.gov/periodic-table/","retrievedAt":"2026-09-05","density":19.282,"meltingPoint":1337.33,"boilingPoint":3129,"discoveredBy":"Middle East","yearDiscovered":null,"electronConfiguration":"[Xe]6s1 4f14 5d10","period":6,"group":11,"detail":{"nameTr":"Altın","summary":"Altın (Au), transition metal sınıfında atom numarası 79 olan bir elementtir. Sanayi, kataliz ve elektronik alanlarında kullanılır.","appearance":"katı hâlde, transition metal görünüm","uses":"Sanayi, kataliz ve elektronik","block":"d","electronegativity":2.54},"media":{"imageUrl":"https://images-of-elements.com/gold.jpg","thumbnailUrl":"https://images-of-elements.com/gold.jpg"},"commerce":{"sellerName":"Sanayi Metalleri Deposu","rating":4.70,"reviewCount":989,"badge":null,"deliveryNote":"Deneme siparişi; gerçek gönderim yapılmaz.","isSimulated":true,"freeShippingEligible":true},"market":{"pricePerGram":75.2500,"stockWeightGrams":1000.0000,"availableStock":1000.0000,"currency":"KREDI","priceSource":"simulation"},"links":{"self":"http://localhost/api/v1/elements/au","history":"http://localhost/api/v1/elements/au/history","ticker":"http://localhost/api/v1/elements/au/ticker","compounds":"http://localhost/api/v1/compounds?element=au","category":"http://localhost/api/v1/categories/transition-metal","scientificSource":"https://pubchem.ncbi.nlm.nih.gov/element/79"}}
        """;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly IntegrationTestContainers _containers;
    private WebApplicationFactory<ElementsController> _app = null!;
    private HttpClient _client = null!;

    public CatalogHttpContractIntegrationTests(IntegrationTestContainers containers)
    {
        _containers = containers;
    }

    public async Task InitializeAsync()
    {
        _app = new WebApplicationFactory<ElementsController>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:DefaultConnection", ConnectionString);
            builder.UseSetting("PriceSimulator:Enabled", "false");
            builder.UseSetting("Inventory:BaseUrl", "");
            IntegrationTestSettings.RabbitMqSettings(_containers)(builder);
        });
        _client = _app.CreateClient();
        await BrokerSpy.UntilAsync(async () => (await _client.GetAsync("/health/ready")).IsSuccessStatusCode, Timeout, "catalog /health/ready");
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    [Fact]
    public async Task Element_IsTheSameTextAsBefore()
    {
        Assert.Equal(Gold, await BodyAsync("/api/v1/elements/au"));
        Assert.Equal(Gold, await BodyAsync("/api/v1/elements/%20AU%20"));
    }

    [Theory]
    [InlineData("/api/v1/elements", 200, "public, max-age=5")]
    [InlineData("/api/v1/elements/random", 200, "no-store, no-cache")]
    [InlineData("/api/v1/elements/xx", 404, "public, max-age=5")]
    [InlineData("/api/v1/elements/119", 404, "public, max-age=5")]
    [InlineData("/api/v1/elements/uue", 404, "public, max-age=5")]
    [InlineData("/api/v1/elements/search", 400, null)]
    [InlineData("/api/v1/elements/compare", 400, null)]
    [InlineData("/api/v1/elements/compare?symbols=au", 400, "public, max-age=5")]
    [InlineData("/api/v1/elements/compare?symbols=h,he,o,n,c,f,ne", 400, "public, max-age=5")]
    [InlineData("/api/v1/elements/compare?symbols=xx,yy", 404, "public, max-age=5")]
    [InlineData("/api/v1/elements/xx/neighbors", 404, "public, max-age=5")]
    [InlineData("/api/v1/elements/xx/related", 404, "public, max-age=5")]
    [InlineData("/api/v1/elements/xx/ticker", 404, "public, max-age=5")]
    [InlineData("/api/v1/elements/xx/history", 200, "max-age=5, private")]
    [InlineData("/api/v1/categories", 200, "public, max-age=300")]
    [InlineData("/api/v1/categories/xx", 404, "public, max-age=300")]
    [InlineData("/api/v1/categories/xx/elements", 404, "public, max-age=5")]
    [InlineData("/api/v1/categories/noble-gas/elements", 200, "public, max-age=5")]
    [InlineData("/api/v1/statistics", 200, "public, max-age=5")]
    [InlineData("/api/v1/statistics/category/xx", 404, "public, max-age=5")]
    [InlineData("/api/v1/market/board", 200, "public, max-age=5")]
    [InlineData("/api/v1/market/movers", 200, "public, max-age=5")]
    public async Task StatusAndCacheHeader_AreTheSameAsBefore(string path, int status, string? cacheControl)
    {
        var response = await _client.GetAsync(path);

        Assert.Equal((HttpStatusCode)status, response.StatusCode);
        Assert.Equal(cacheControl, response.Headers.CacheControl?.ToString());
        Assert.Equal(status == 200 ? "application/json" : "application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    // Links repeat every other parameter, escaped, and drop the paging keys whatever their case.
    [InlineData("/api/v1/elements?category=metal&Page=2&pageSize=1&x=a%20b",
        """{"count":81,"pages":81,"next":"http://localhost/api/v1/elements?category=metal&x=a%20b&page=3&pageSize=1","prev":"http://localhost/api/v1/elements?category=metal&x=a%20b&page=1&pageSize=1"}""")]
    [InlineData("/api/v1/elements", """{"count":118,"pages":6,"next":"http://localhost/api/v1/elements?page=2&pageSize=20","prev":null}""")]
    [InlineData("/api/v1/elements?pageSize=0&page=-3", """{"count":118,"pages":6,"next":"http://localhost/api/v1/elements?page=2&pageSize=20","prev":null}""")]
    [InlineData("/api/v1/elements?pageSize=1000", """{"count":118,"pages":2,"next":"http://localhost/api/v1/elements?page=2&pageSize=100","prev":null}""")]
    [InlineData("/api/v1/elements?group=99", """{"count":0,"pages":1,"next":null,"prev":null}""")]
    [InlineData("/api/v1/elements/search?q=iyot", """{"count":1,"pages":1,"next":null,"prev":null}""")]
    // U+FFFE is not a character: no name has it, and asking for it is not an error of the server.
    [InlineData("/api/v1/elements/search?q=%EF%BF%BE", """{"count":0,"pages":1,"next":null,"prev":null}""")]
    // The category pages keep the slug as it was typed, drop other parameters, and an empty category has 0 pages.
    [InlineData("/api/v1/categories/Transition-metal/elements?page=2&pageSize=10&x=1",
        """{"count":35,"pages":4,"next":"http://localhost/api/v1/categories/Transition-metal/elements?page=3&pageSize=10","prev":"http://localhost/api/v1/categories/Transition-metal/elements?page=1&pageSize=10"}""")]
    [InlineData("/api/v1/categories/unknown-but-predicted-to-be-an-alkali-metal/elements", """{"count":0,"pages":0,"next":null,"prev":null}""")]
    public async Task PagingBlock_IsTheSameTextAsBefore(string path, string expectedInfo)
    {
        Assert.StartsWith($$"""{"info":{{expectedInfo}},"results":[""", await BodyAsync(path));
    }

    [Fact]
    public async Task Comparison_KeepsTheRequestedOrder_AndDropsUnknownSymbols()
    {
        var body = await BodyAsync("/api/v1/elements/compare?symbols=cu,xx,Ag");

        Assert.EndsWith(""""comparison":{"symbols":["Cu","Ag"],"cheapestSymbol":"Cu","mostExpensiveSymbol":"Ag","heaviestSymbol":"Ag","lightestSymbol":"Cu","highestMeltingSymbol":"Cu","densestSymbol":"Ag"}}"""", body);
    }

    [Fact]
    public async Task CategoryAndStatistics_AreTheSameTextAsBefore()
    {
        Assert.Equal(
            """{"id":7,"name":"noble gas","slug":"noble-gas","description":"noble gas group elements.","links":{"self":"http://localhost/api/v1/categories/noble-gas","elements":"http://localhost/api/v1/categories/noble-gas/elements"}}""",
            await BodyAsync("/api/v1/categories/NOBLE-GAS"));
        Assert.Equal(
            """{"count":7,"averagePrice":0.9953,"medianPrice":0.2770,"cheapest":{"symbol":"Og","name":"Oganesson","value":0.0847},"mostExpensive":{"symbol":"He","name":"Helium","value":4.7619},"heaviest":{"symbol":"Og","name":"Oganesson","value":294.0000},"highestMelting":{"symbol":"Rn","name":"Radon","value":202.0000},"totalAvailableStock":69671.5900,"countByCategory":{"noble gas":6,"unknown, predicted to be noble gas":1},"countByPhase":{"Gas":6,"Solid":1},"countByBlock":{"p":6,"s":1}}""",
            await BodyAsync("/api/v1/statistics/category/noble"));
    }

    [Fact]
    public async Task TickerHistoryAndBoard_AreTheSameTextAsBefore()
    {
        // Platinum only: three points in the last 24 hours and one before, one order and one sale in the window.
        var now = DateTime.UtcNow;
        now = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, DateTimeKind.Utc);
        var ids = Enumerable.Range(1, 4).Select(n => new Guid(n, 0, 0, new byte[8])).ToArray();
        await ExecuteAsync(
            """
            UPDATE "ChemicalElements" SET "PricePerGram" = 90 WHERE "Symbol" = 'Pt';
            INSERT INTO "PriceHistories" ("Id", "ElementSymbol", "Price", "Timestamp") VALUES
              (@id0, 'Pt', 500, @now - interval '25 hours'), (@id1, 'Pt', 80, @now - interval '20 hours'),
              (@id2, 'Pt', 95.5, @now - interval '2 hours'), (@id3, 'Pt', 88.25, @now - interval '1 hour');
            INSERT INTO "StockReservations" ("OrderId", "ElementSymbol", "Quantity", "Status", "CreatedAt") VALUES
              (@id0, 'Pt', 2.5, 'Priced', @now), (@id1, 'Pt', 1, 'SoldPriced', @now),
              (@id2, 'Pt', 4, 'Released', @now), (@id3, 'Pt', 8, 'Priced', @now - interval '25 hours');
            """, ids, now);
        string At(int hoursAgo) => now.AddHours(-hoursAgo).ToString("yyyy-MM-ddTHH:mm:ssZ");

        Assert.Equal(
            $$"""{"symbol":"Pt","last":90.0000,"bid":89.2800,"ask":90.7200,"spreadPct":0.008,"change24hPct":12.500,"high24h":95.5000,"low24h":80.0000,"volume24hGrams":3.5000,"sparkline":[{"t":"{{At(25)}}","price":500.0000},{"t":"{{At(20)}}","price":80.0000},{"t":"{{At(2)}}","price":95.5000},{"t":"{{At(1)}}","price":88.2500}],"availableStock":500.0000,"currency":"KREDI","priceSource":"simulation","updatedAt":"T"}""",
            await BodyAsync("/api/v1/elements/pt/ticker"));
        Assert.Equal(
            $$"""[{"id":"{{ids[3]}}","elementSymbol":"Pt","price":88.2500,"timestamp":"{{At(1)}}"},{"id":"{{ids[2]}}","elementSymbol":"Pt","price":95.5000,"timestamp":"{{At(2)}}"}]""",
            await BodyAsync("/api/v1/elements/pt/history?limit=2"));

        // The board and the movers show the same figures; both are kept for a few seconds, so another test may have
        // filled them just before the rows above were written.
        const string row = """{"symbol":"Pt","last":90.0000,"change24hPct":12.500,"bid":89.2800,"ask":90.7200,"availableStock":500.0000,"currency":"KREDI","priceSource":"simulation","updatedAt":"T"}""";
        await BrokerSpy.UntilAsync(async () => (await BodyAsync("/api/v1/market/board")).Contains(row), Timeout, "the platinum row on the board");
        Assert.Equal($"[{row}]", await BodyAsync("/api/v1/market/movers?limit=0"));
        Assert.Equal(118, JsonDocument.Parse(await BodyAsync("/api/v1/market/board")).RootElement.GetArrayLength());
    }

    [Theory]
    // On a server whose culture is Turkish, lower-casing "I" gives "ı": iodine, indium and the actinides answered
    // 404 there. The answer must not depend on the culture of the machine.
    [InlineData("/api/v1/elements/I", 200)]
    [InlineData("/api/v1/elements/IN/ticker", 200)]
    [InlineData("/api/v1/elements/compare?symbols=I,LI", 200)]
    [InlineData("/api/v1/categories/ACTINIDE", 200)]
    [InlineData("/api/v1/categories/ACTINIDE/elements", 200)]
    // Text no symbol can have is an unknown symbol, not a database error (Postgres refuses a NUL character).
    [InlineData("/api/v1/elements/compare?symbols=%00,au", 200)]
    [InlineData("/api/v1/elements/compare?symbols=%00,%00", 404)]
    public async Task SymbolsAndSlugs_AreRead_WhateverTheServerCultureOrTheText(string path, int status)
    {
        var before = CultureInfo.DefaultThreadCurrentCulture;
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
        try
        {
            Assert.Equal((HttpStatusCode)status, (await _client.GetAsync(path)).StatusCode);
        }
        finally
        {
            CultureInfo.DefaultThreadCurrentCulture = before;
        }
    }

    private string ConnectionString => IntegrationTestSettings.BuildPostgresConnection(_containers, "element_market_db");

    /// <summary>The body as text, with the moment of the answer replaced by "T".</summary>
    private async Task<string> BodyAsync(string path) =>
        Regex.Replace(await _client.GetStringAsync(path), "\"updatedAt\":\"[^\"]+\"", "\"updatedAt\":\"T\"");

    private async Task ExecuteAsync(string sql, Guid[] ids, DateTime now)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("now", now);
        for (var index = 0; index < ids.Length; index++)
        {
            command.Parameters.AddWithValue($"id{index}", ids[index]);
        }

        await command.ExecuteNonQueryAsync();
    }
}
