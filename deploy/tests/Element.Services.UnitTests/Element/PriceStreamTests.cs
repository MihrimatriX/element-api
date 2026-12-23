using System.Net.ServerSentEvents;
using System.Text.Json;
using Element.Services.Element.API.Controllers;
using Element.Services.Element.API.Streaming;
using Element.Services.Element.Core.Domain;
using Element.Shared.Events;
using FluentAssertions;
using MassTransit;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Element.Services.UnitTests.Element;

/// <summary>
/// The live price stream without a broker or a socket: what one frame says, who receives it, what a slow or
/// an extra connection costs, and the events one connection sees from open to close.
/// </summary>
public class PriceStreamTests
{
    private static readonly DateTime ChangedAt = new(2026, 11, 30, 10, 0, 15, DateTimeKind.Utc);
    private static readonly Spread OnePercent = Spread.FromSetting(0.01m);
    private static readonly TimeSpan NoKeepAlive = TimeSpan.FromMinutes(5);

    [Fact]
    public void Frame_GivesEachPriceTheQuoteFieldsOfABoardRow()
    {
        var message = new ElementPricesChangedEvent(ChangedAt, [new ElementPriceItem("Au", 110m), new ElementPriceItem("Xx", 2m)]);
        var openPrices = new Dictionary<string, decimal> { ["Au"] = 100m };

        var frame = PriceStreamFrame.From(message, openPrices, OnePercent);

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

        PriceStreamFrame.From(blank, new Dictionary<string, decimal>(), OnePercent).Prices.Should().ContainSingle(quote => quote.Symbol == "Ag");
        PriceStreamFrame.From(missing, new Dictionary<string, decimal>(), OnePercent).Prices.Should().BeEmpty();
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
    public void Hub_ConnectionsArrivingAtTheSameInstant_NeverExceedTheCap()
    {
        const int cap = 3;
        const int callers = 8;
        for (var round = 0; round < 200; round++)
        {
            var hub = new PriceStreamHub(cap);
            using var start = new Barrier(callers);
            var accepted = 0;
            var threads = Enumerable.Range(0, callers).Select(_ => new Thread(() =>
            {
                start.SignalAndWait();
                if (hub.TrySubscribe() is not null)
                {
                    Interlocked.Increment(ref accepted);
                }
            })).ToList();
            threads.ForEach(thread => thread.Start());
            threads.ForEach(thread => thread.Join());

            accepted.Should().Be(cap, "round {0}", round);
        }
    }

    [Fact]
    public async Task Stream_WhoseResponseNeverStarts_StillGivesItsPlaceBack()
    {
        // The client can be gone before the first event is written: nobody then reads the events to their end.
        var hub = new PriceStreamHub(maxConnections: 1);
        var response = new FinishedResponse();
        var http = new DefaultHttpContext();
        http.Features.Set<IHttpResponseFeature>(response);
        var host = new ApplicationLifetime(NullLogger<ApplicationLifetime>.Instance);
        var controller = new MarketStreamController(hub, host) { ControllerContext = new ControllerContext { HttpContext = http } };

        controller.Stream(CancellationToken.None);
        hub.ConnectionCount.Should().Be(1);
        await response.FinishAsync();

        hub.ConnectionCount.Should().Be(0);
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
    public async Task AnEventThatArrivesAfterANewerOne_DoesNotBringTheOldPriceBack()
    {
        // The outboxes of two trades, or of two replicas, send at the same time, so events overtake each other.
        var hub = new PriceStreamHub(maxConnections: 1);
        using var visitor = hub.TrySubscribe()!;
        var consumer = Consumer(hub);

        await consumer.Consume(Event(ChangedAt.AddSeconds(2), ("Au", 102m)));
        await consumer.Consume(Event(ChangedAt.AddSeconds(1), ("AU", 101m), ("Ag", 5m)));
        await consumer.Consume(Event(ChangedAt, ("Au", 100m)));
        await consumer.Consume(Event(ChangedAt.AddSeconds(2), ("Au", 102m)));

        // A tick that was overtaken by a trade still brings the prices of the other elements.
        PricesSeenBy(visitor).Should().Equal(["Au 102", "Ag 5", "Au 102"]);
    }

    [Fact]
    public async Task AnOldEvent_IsRecognised_AlsoWhenNobodyWasWatchingAtTheNewerOne()
    {
        var hub = new PriceStreamHub(maxConnections: 1);
        var consumer = Consumer(hub);
        await consumer.Consume(Event(ChangedAt.AddSeconds(2), ("Au", 102m)));

        // This visitor has read 102 from the board.
        using var visitor = hub.TrySubscribe()!;
        await consumer.Consume(Event(ChangedAt.AddSeconds(1), ("Au", 101m)));

        PricesSeenBy(visitor).Should().BeEmpty();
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

    private static PriceStreamConsumer Consumer(PriceStreamHub hub) =>
        new(hub, new StreamedPrices(), new FixedReads(), OnePercent, NullLogger<PriceStreamConsumer>.Instance);

    private static ConsumeContext<ElementPricesChangedEvent> Event(DateTime changedAt, params (string Symbol, decimal Price)[] prices)
    {
        var message = new ElementPricesChangedEvent(changedAt, prices.Select(item => new ElementPriceItem(item.Symbol, item.Price)).ToList());
        return Mock.Of<ConsumeContext<ElementPricesChangedEvent>>(context => context.Message == message);
    }

    private static List<string> PricesSeenBy(PriceStreamHub.Subscription visitor)
    {
        var seen = new List<string>();
        while (visitor.Frames.TryRead(out var frame))
        {
            using var json = JsonDocument.Parse(frame);
            seen.AddRange(json.RootElement.GetProperty("prices").EnumerateArray()
                .Select(quote => $"{quote.GetProperty("symbol").GetString()} {quote.GetProperty("last").GetDecimal():0}"));
        }

        return seen;
    }

    /// <summary>A response that runs its completion callbacks when told, as the server does at the end of a request.</summary>
    private sealed class FinishedResponse : HttpResponseFeature
    {
        private readonly List<(Func<object, Task> Callback, object State)> _completed = [];

        public override void OnCompleted(Func<object, Task> callback, object state) => _completed.Add((callback, state));

        public async Task FinishAsync()
        {
            foreach (var (callback, state) in _completed)
            {
                await callback(state);
            }
        }
    }

    private static async Task<(string EventType, string Data)> NextAsync(IAsyncEnumerator<SseItem<string>> events)
    {
        (await events.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10))).Should().BeTrue();
        return (events.Current.EventType, events.Current.Data);
    }
}
