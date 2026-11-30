using System.Net.ServerSentEvents;
using System.Text.Json;
using Element.Services.Element.API.Streaming;
using Element.Shared.Events;
using FluentAssertions;

namespace Element.Services.UnitTests.Element;

/// <summary>
/// The live price stream without a broker or a socket: what one frame says, who receives it, what a slow or
/// an extra connection costs, and the events one connection sees from open to close.
/// </summary>
public class PriceStreamTests
{
    private static readonly DateTime ChangedAt = new(2026, 11, 30, 10, 0, 15, DateTimeKind.Utc);
    private static readonly TimeSpan NoKeepAlive = TimeSpan.FromMinutes(5);

    [Fact]
    public void Frame_GivesEachPriceTheQuoteFieldsOfABoardRow()
    {
        var message = new ElementPricesChangedEvent(ChangedAt, [new ElementPriceItem("Au", 110m), new ElementPriceItem("Xx", 2m)]);
        var openPrices = new Dictionary<string, decimal> { ["Au"] = 100m };

        var frame = PriceStreamFrame.From(message, openPrices, spreadPct: 0.01m);

        frame.ChangedAt.Should().Be(ChangedAt);
        frame.Prices.Should().Equal(
            new PriceStreamQuote("Au", Last: 110m, Change24hPct: 10m, Bid: 108.9m, Ask: 111.1m),
            // No price in the last 24 hours to compare with: the change is unknown, not zero.
            new PriceStreamQuote("Xx", Last: 2m, Change24hPct: null, Bid: 1.98m, Ask: 2.02m));
    }

    [Fact]
    public void Frame_SkipsAnItemWithoutASymbol_AndAMessageWithoutPricesGivesAnEmptyFrame()
    {
        var blank = new ElementPricesChangedEvent(ChangedAt, [new ElementPriceItem(" ", 1m), new ElementPriceItem("Ag", 1m)]);
        var missing = new ElementPricesChangedEvent(ChangedAt, null!);

        PriceStreamFrame.From(blank, new Dictionary<string, decimal>(), 0.01m).Prices.Should().ContainSingle(quote => quote.Symbol == "Ag");
        PriceStreamFrame.From(missing, new Dictionary<string, decimal>(), 0.01m).Prices.Should().BeEmpty();
    }

    [Fact]
    public void Frame_IsWrittenInCamelCaseWithNumbers_LikeTheBoardAnswer()
    {
        var frame = new PriceStreamFrame(ChangedAt, [new PriceStreamQuote("Au", 110.5m, null, 109.4m, 111.6m)]);

        using var json = JsonDocument.Parse(frame.ToJson());

        json.RootElement.GetProperty("changedAt").GetDateTime().Should().Be(ChangedAt);
        var quote = json.RootElement.GetProperty("prices")[0];
        quote.GetProperty("symbol").GetString().Should().Be("Au");
        quote.GetProperty("last").GetDecimal().Should().Be(110.5m);
        quote.GetProperty("change24hPct").ValueKind.Should().Be(JsonValueKind.Null);
        quote.GetProperty("bid").GetDecimal().Should().Be(109.4m);
        quote.GetProperty("ask").GetDecimal().Should().Be(111.6m);
    }

    [Fact]
    public void Hub_PublishReachesEveryOpenConnection_AndNotOneThatLeft()
    {
        var hub = new PriceStreamHub(maxConnections: 10);
        using var first = hub.TrySubscribe()!;
        using var second = hub.TrySubscribe()!;
        var gone = hub.TrySubscribe()!;
        gone.Dispose();

        hub.Publish("frame-1");

        first.Frames.TryRead(out var forFirst).Should().BeTrue();
        second.Frames.TryRead(out var forSecond).Should().BeTrue();
        (forFirst, forSecond).Should().Be(("frame-1", "frame-1"));
        gone.Frames.TryRead(out _).Should().BeFalse();
        hub.ConnectionCount.Should().Be(2);
    }

    [Fact]
    public void Hub_WhenFull_RefusesTheNextConnection_UntilOneLeaves()
    {
        var hub = new PriceStreamHub(maxConnections: 2);
        var first = hub.TrySubscribe();
        using var second = hub.TrySubscribe();

        hub.TrySubscribe().Should().BeNull();

        first!.Dispose();
        first.Dispose(); // leaving twice frees one place, not two
        using var third = hub.TrySubscribe();
        third.Should().NotBeNull();
        hub.TrySubscribe().Should().BeNull();
    }

    [Fact]
    public void Hub_AConnectionThatDoesNotRead_LosesItsOldestFrames_AndKeepsTheNewest()
    {
        var hub = new PriceStreamHub(maxConnections: 1);
        using var slow = hub.TrySubscribe()!;
        var published = PriceStreamHub.FramesBufferedPerConnection + 3;

        for (var number = 1; number <= published; number++)
        {
            hub.Publish($"frame-{number}");
        }

        var kept = new List<string>();
        while (slow.Frames.TryRead(out var frame))
        {
            kept.Add(frame);
        }

        kept.Should().HaveCount(PriceStreamHub.FramesBufferedPerConnection);
        kept.First().Should().Be("frame-4");
        kept.Last().Should().Be($"frame-{published}");
    }

    [Fact]
    public async Task Events_OpenWithReady_ThenCarryEachFrame_AndEndWhenTheClientLeaves()
    {
        var hub = new PriceStreamHub(maxConnections: 1);
        using var clientLeft = new CancellationTokenSource();
        await using var events = PriceStreamEvents
            .ReadAsync(hub.TrySubscribe()!, NoKeepAlive, clientLeft.Token)
            .GetAsyncEnumerator();

        (await NextAsync(events)).Should().Be((PriceStreamEvents.Ready, "{}"));
        events.Current.ReconnectionInterval.Should().Be(TimeSpan.FromSeconds(5));

        hub.Publish("""{"prices":[]}""");
        (await NextAsync(events)).Should().Be((PriceStreamEvents.Prices, """{"prices":[]}"""));

        await clientLeft.CancelAsync();
        (await events.MoveNextAsync()).Should().BeFalse("a closed connection ends the stream without an exception");
        hub.ConnectionCount.Should().Be(0, "the place is free for the next connection");
    }

    [Fact]
    public async Task Events_WhenNothingChanges_SendAPing_SoProxiesKeepTheConnection()
    {
        var hub = new PriceStreamHub(maxConnections: 1);
        using var clientLeft = new CancellationTokenSource();
        await using var events = PriceStreamEvents
            .ReadAsync(hub.TrySubscribe()!, keepAliveInterval: TimeSpan.FromMilliseconds(50), clientLeft.Token)
            .GetAsyncEnumerator();
        await NextAsync(events);

        (await NextAsync(events)).Should().Be((PriceStreamEvents.Ping, "{}"));

        // A frame after the quiet spell still arrives: the ping did not end the stream.
        hub.Publish("frame");
        (await NextAsync(events)).Should().Be((PriceStreamEvents.Prices, "frame"));
    }

    private static async Task<(string EventType, string Data)> NextAsync(IAsyncEnumerator<SseItem<string>> events)
    {
        (await events.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10))).Should().BeTrue();
        return (events.Current.EventType, events.Current.Data);
    }
}
