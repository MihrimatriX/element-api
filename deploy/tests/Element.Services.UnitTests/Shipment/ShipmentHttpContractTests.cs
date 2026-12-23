using System.Net;
using System.Text.Json;
using Element.Services.Shipment.API;
using Element.Services.Shipment.Core.Application;
using Element.Services.Shipment.Infrastructure.Data;
using Element.Services.Shipment.Infrastructure.Entities;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Element.Services.UnitTests.Shipment;

/// <summary>
/// The read API as its callers see it: real HTTP on a free local port, so routing, binding, the key check, the
/// status codes and the JSON are all the ones the service answers with.
/// </summary>
public sealed class ShipmentHttpContractTests : IAsyncLifetime
{
    private const string Key = "test-internal-key";
    private static readonly DateTime Now = new(2026, 10, 22, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Owner = Guid.Parse("8d3f0b52-7d0c-4a55-9d3f-0b527d0c4a55");
    private static readonly Guid OrderId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private readonly Guid _shipmentId = Guid.NewGuid();
    private WebApplication _app = null!;

    public async Task InitializeAsync()
    {
        _app = await StartAsync(Key);
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    [Fact]
    public async Task OneShipment_IsAnsweredInThisJson()
    {
        using var response = await GetAsync($"/api/v1/shipments/{_shipmentId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            $$"""{"id":"{{_shipmentId}}","orderId":"{{OrderId}}","customerId":"{{Owner}}","elementSymbol":"Au","quantity":2.5,"status":"Shipped","trackingNumber":"TRK-0123456789ABCDEF","createdAt":"2026-10-22T12:00:00Z","dispatchedAt":"2026-10-22T12:00:00Z","isShipped":true}""",
            await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Search_IsAnsweredAsAPage()
    {
        using var response = await GetAsync($"/api/v1/shipments?orderId={OrderId}");

        var page = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(["count", "page", "pageSize", "results"], page.EnumerateObject().Select(property => property.Name));
        Assert.Equal((1, 1, 20), (page.GetProperty("count").GetInt32(), page.GetProperty("page").GetInt32(), page.GetProperty("pageSize").GetInt32()));
        var row = Assert.Single(page.GetProperty("results").EnumerateArray());
        Assert.Equal(
            ["id", "orderId", "customerId", "elementSymbol", "quantity", "status", "trackingNumber", "createdAt", "dispatchedAt", "isShipped"],
            row.EnumerateObject().Select(property => property.Name));
        Assert.Equal(_shipmentId, row.GetProperty("id").GetGuid());
    }

    [Theory]
    [InlineData("page=0&pageSize=0", 1, 20)]
    [InlineData("page=-3&pageSize=101", 1, 20)]
    [InlineData("page=2&pageSize=100", 2, 100)]
    public async Task Search_PageValuesOutOfRange_FallBackToTheDefaults(string query, int page, int pageSize)
    {
        using var response = await GetAsync($"/api/v1/shipments?{query}");

        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal((page, pageSize), (body.GetProperty("page").GetInt32(), body.GetProperty("pageSize").GetInt32()));
    }

    [Fact]
    public async Task Search_FarBeyondTheLastPage_IsAnEmptyPage()
    {
        // (page - 1) * pageSize does not fit an int; it wrapped to a negative offset, which PostgreSQL refuses.
        using var response = await GetAsync($"/api/v1/shipments?page={int.MaxValue}&pageSize=20");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(1, body.GetProperty("count").GetInt32());
        Assert.Empty(body.GetProperty("results").EnumerateArray());
    }

    [Fact]
    public async Task Search_ShipmentsOfTheSameInstant_AreOnExactlyOnePageEach()
    {
        var ids = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).OrderDescending().ToList();
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShipmentDbContext>();
            db.Shipments.AddRange(ids.Select(id => Row(id, Guid.NewGuid(), "Zn", $"TRK-{id:N}")));
            await db.SaveChangesAsync();
        }

        var paged = new List<Guid>();
        for (var page = 1; page <= 3; page++)
        {
            using var response = await GetAsync($"/api/v1/shipments?q=Zn&page={page}&pageSize=2");
            var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
            paged.AddRange(body.GetProperty("results").EnumerateArray().Select(row => row.GetProperty("id").GetGuid()));
        }

        // The id decides, not the order in which the store happens to return them.
        Assert.Equal(ids.Order(), paged);
    }

    [Theory]
    [InlineData("/api/v1/shipments")]
    [InlineData("/api/v1/shipments/00000000-0000-0000-0000-000000000001")]
    [InlineData("/api/v1/shipments/track/TRK-0123456789ABCDEF")]
    public async Task EveryRoute_WithoutTheInternalKey_Is401(string path)
    {
        foreach (var key in new[] { null, "", "wrong-key", Key + "x", Key.ToUpperInvariant() })
        {
            using var response = await GetAsync(path, key);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal(("Unauthorized", 401), (problem.GetProperty("title").GetString(), problem.GetProperty("status").GetInt32()));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task WithoutAConfiguredKey_NobodyGetsIn(string? configuredKey)
    {
        await using var unconfigured = await StartAsync(configuredKey);
        using var client = new HttpClient { BaseAddress = new Uri(unconfigured.Urls.Single()) };
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/shipments");
        request.Headers.TryAddWithoutValidation("INTERNAL_API_KEY", configuredKey ?? "");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Track_OwnersNumber_IsTheShipment_AndEveryoneElsesAnswerIsTheSame404()
    {
        using var own = await GetAsync("/api/v1/shipments/track/TRK-0123456789ABCDEF", userId: Owner.ToString().ToUpperInvariant());
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.True(JsonDocument.Parse(await own.Content.ReadAsStringAsync()).RootElement.GetProperty("isShipped").GetBoolean());

        var answers = new List<string>();
        foreach (var (number, user) in new (string, string?)[]
                 {
                     ("TRK-0123456789ABCDEF", Guid.NewGuid().ToString()),
                     ("TRK-NOPE", Owner.ToString()),
                     ("TRK-0123456789ABCDEF", "not-a-guid"),
                     ("TRK-0123456789ABCDEF", null),
                 })
        {
            using var response = await GetAsync($"/api/v1/shipments/track/{number}", userId: user);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
            answers.Add(string.Join(",", problem.EnumerateObject().Where(property => property.Name != "traceId")));
        }

        Assert.Single(answers.Distinct());
    }

    private async Task<HttpResponseMessage> GetAsync(string path, string? key = Key, string? userId = null)
    {
        using var client = new HttpClient { BaseAddress = new Uri(_app.Urls.Single()) };
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (key is not null) request.Headers.TryAddWithoutValidation("INTERNAL_API_KEY", key);
        if (userId is not null) request.Headers.TryAddWithoutValidation("X-User-Id", userId);
        return await client.SendAsync(request);
    }

    private async Task<WebApplication> StartAsync(string? key)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Configuration["INTERNAL_API_KEY"] = key;
        var database = Guid.NewGuid().ToString();
        builder.Services.AddDbContext<ShipmentDbContext>(options => options.UseInMemoryDatabase(database));
        builder.Services.AddScoped<IShipmentQueries, EfShipmentQueries>();
        builder.Services.AddShipmentHttpApi();
        var app = builder.Build();
        app.MapControllers();

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShipmentDbContext>();
            db.Shipments.Add(Row(_shipmentId, OrderId, "Au", "TRK-0123456789ABCDEF"));
            await db.SaveChangesAsync();
        }

        await app.StartAsync();
        return app;
    }

    private static ShipmentRecord Row(Guid id, Guid orderId, string symbol, string trackingNumber) => new()
    {
        Id = id,
        OrderId = orderId,
        CustomerId = Owner.ToString(),
        ElementSymbol = symbol,
        Quantity = 2.5m,
        Status = "Shipped",
        TrackingNumber = trackingNumber,
        CreatedAt = Now,
        DispatchedAt = Now,
    };
}
