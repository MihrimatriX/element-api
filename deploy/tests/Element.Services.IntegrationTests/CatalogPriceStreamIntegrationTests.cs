using System.Globalization;
using System.Net;
using System.Net.ServerSentEvents;
using System.Text.Json;
using Element.Services.Element.API.Controllers;
using Element.Services.Element.API.Streaming;
using Element.Services.Element.Core.Domain;
using Element.Services.IntegrationTests.Infrastructure;
using Element.Shared.Events;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;

namespace Element.Services.IntegrationTests;

/// <summary>
/// The catalogue's price event and live stream against real Postgres and RabbitMQ (review finding 4): a simulator
/// tick is one event with every price, a committed price reaches an open stream with the quote fields of the
/// board, and a full replica turns the next connection away instead of taking it.
/// </summary>
[Trait("Category", "Integration")]
public class CatalogPriceStreamIntegrationTests : IClassFixture<IntegrationTestContainers>
{
    private const string StreamPath = "/api/v1/market/stream";
    private const int ElementCount = 118;
    private const decimal DefaultSpreadPct = 0.008m;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly IntegrationTestContainers _containers;

    public CatalogPriceStreamIntegrationTests(IntegrationTestContainers containers)
    {
        _containers = containers;
    }

    [Fact]
    public async Task SimulatorTick_IsOneEventWithEveryPrice_NotOneEventPerElement()
    {
        await using var spy = await BrokerSpy.ListenAsync(_containers, nameof(ElementPricesChangedEvent));
        await using var app = await StartCatalogAsync(simulator: true);

        var events = new List<JsonElement>();
        await BrokerSpy.UntilAsync(async () =>
        {
            events.AddRange(await spy.DrainAsync());
            return events.Count >= 1;
        }, Timeout, "the event of the first tick (15 s after start)");

        var message = events[0].GetProperty("message");
        var prices = message.GetProperty("prices").EnumerateArray().ToList();
        Assert.Equal(ElementCount, prices.Count);
        Assert.Equal(ElementCount, prices.Select(price => price.GetProperty("symbol").GetString()).Distinct().Count());

        // The event says what was committed: every price in it is the price of that element's newest history point.
        var changedAt = message.GetProperty("changedAt").GetDateTime();
        var gold = prices.Single(price => price.GetProperty("symbol").GetString() == "Au");
        Assert.Equal(
            await ScalarAsync<decimal>("""SELECT "Price" FROM "PriceHistories" WHERE "ElementSymbol" = 'Au' AND "Timestamp" = @at""", changedAt),
            decimal.Parse(gold.GetProperty("price").GetString()!, CultureInfo.InvariantCulture));
        Assert.Equal(ElementCount, await ScalarAsync<long>("""SELECT count(*) FROM "PriceHistories" WHERE "Timestamp" = @at""", changedAt));
    }

    [Fact]
    public async Task OpenStream_GetsReady_ThenTheCommittedPriceOfASale_WithTheQuoteFieldsOfTheBoard()
    {
        await using var app = await StartCatalogAsync();
        using var client = app.CreateClient();
        using var response = await client.GetAsync(StreamPath, HttpCompletionOption.ResponseHeadersRead);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore, "a proxy or a browser must not cache the stream");

        await using var body = await response.Content.ReadAsStreamAsync();
        await using var events = SseParser.Create(body).EnumerateAsync().GetAsyncEnumerator();
        Assert.Equal(PriceStreamEvents.Ready, (await NextAsync(events)).EventType);

        await using var spy = await BrokerSpy.ListenAsync(_containers, nameof(ElementPricesChangedEvent));
        await BrokerSpy.PublishAsync(_containers, nameof(ElementSoldEvent),
            new { elementSymbol = "Pd", grams = 4m, customerId = Guid.NewGuid() }, Guid.NewGuid());

        var priceEvent = await NextAsync(events, PriceStreamEvents.Prices);
        using var frame = JsonDocument.Parse(priceEvent.Data);
        var quote = Assert.Single(frame.RootElement.GetProperty("prices").EnumerateArray().ToList());
        var committed = await ScalarAsync<decimal>("""SELECT "PricePerGram" FROM "ChemicalElements" WHERE "Symbol" = 'Pd'""");
        var (bid, ask) = MarketMaker.Quotes(committed, DefaultSpreadPct);

        Assert.Equal("Pd", quote.GetProperty("symbol").GetString());
        Assert.Equal(committed, quote.GetProperty("last").GetDecimal());
        Assert.Equal((bid, ask), (quote.GetProperty("bid").GetDecimal(), quote.GetProperty("ask").GetDecimal()));
        // The sale's own history point is in the window, so there is a start price to compare with.
        Assert.Equal(JsonValueKind.Number, quote.GetProperty("change24hPct").ValueKind);
        Assert.Equal(JsonValueKind.String, frame.RootElement.GetProperty("changedAt").ValueKind);

        // The stream only reads: its consumer has no inbox row, unlike the consumers that change data.
        var sent = Assert.Single(await spy.DrainAsync());
        Assert.Equal(0, await ScalarAsync<long>(
            """SELECT count(*) FROM "InboxState" WHERE "MessageId" = @id""", id: sent.GetProperty("messageId").GetGuid()));
    }

    [Fact]
    public async Task FullReplica_AnswersTheNextConnection503WithRetryAfter_AndTakesItOnceAPlaceIsFree()
    {
        await using var app = await StartCatalogAsync(maxConnections: 1);
        using var client = app.CreateClient();
        var first = await client.GetAsync(StreamPath, HttpCompletionOption.ResponseHeadersRead);

        using (var refused = await client.GetAsync(StreamPath, HttpCompletionOption.ResponseHeadersRead))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
            Assert.Equal("application/problem+json", refused.Content.Headers.ContentType?.MediaType);
            Assert.Equal(TimeSpan.FromSeconds(30), refused.Headers.RetryAfter?.Delta);
        }

        // The first reader leaves: its place is free again without a restart.
        first.Dispose();
        HttpResponseMessage? second = null;
        await BrokerSpy.UntilAsync(async () =>
        {
            second?.Dispose();
            second = await client.GetAsync(StreamPath, HttpCompletionOption.ResponseHeadersRead);
            return second.StatusCode == HttpStatusCode.OK;
        }, Timeout, "a free place after the first connection closed");
        second!.Dispose();
    }

    private static async Task<SseItem<string>> NextAsync(IAsyncEnumerator<SseItem<string>> events, string? eventType = null)
    {
        while (true)
        {
            Assert.True(await events.MoveNextAsync().AsTask().WaitAsync(Timeout), "the stream ended");
            if (eventType is null || events.Current.EventType == eventType)
            {
                return events.Current;
            }
        }
    }

    private async Task<WebApplicationFactory<ElementsController>> StartCatalogAsync(bool simulator = false, int? maxConnections = null)
    {
        var factory = new WebApplicationFactory<ElementsController>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("ConnectionStrings:DefaultConnection", ConnectionString);
                builder.UseSetting("PriceSimulator:Enabled", simulator ? "true" : "false");
                builder.UseSetting("Inventory:BaseUrl", "");
                if (maxConnections is not null)
                {
                    builder.UseSetting("Market:StreamMaxConnections", maxConnections.Value.ToString(CultureInfo.InvariantCulture));
                }

                IntegrationTestSettings.RabbitMqSettings(_containers)(builder);
            });

        // Ready = Postgres reachable and the receive endpoints (the stream's own queue too) bound.
        var client = factory.CreateClient();
        await BrokerSpy.UntilAsync(async () => (await client.GetAsync("/health/ready")).IsSuccessStatusCode,
            Timeout, "catalog /health/ready");
        return factory;
    }

    private string ConnectionString => IntegrationTestSettings.BuildPostgresConnection(_containers, "element_market_db");

    private async Task<T> ScalarAsync<T>(string sql, DateTime? at = null, Guid? id = null)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        if (at is not null)
        {
            command.Parameters.AddWithValue("at", at.Value);
        }

        if (id is not null)
        {
            command.Parameters.AddWithValue("id", id.Value);
        }

        return (T)(await command.ExecuteScalarAsync())!;
    }
}
