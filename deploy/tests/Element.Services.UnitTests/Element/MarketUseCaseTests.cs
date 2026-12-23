using Element.Services.Element.Core.Application;
using Element.Services.Element.Core.Application.Ports;
using Element.Services.Element.Core.Domain;
using Element.Services.Element.Core.Entities;
using FluentAssertions;

namespace Element.Services.UnitTests.Element;

/// <summary>
/// The four use cases that change the market, against an in-memory store: a trade moves a price once and is
/// announced, a tick moves every price in one message, and stock is taken over without ever going back in time.
/// </summary>
public class MarketUseCaseTests
{
    private static readonly ElementSymbol Au = ElementSymbol.Parse("Au");

    private readonly ManualClock _clock = new();
    private readonly ChemicalElement _gold = new() { Symbol = "Au", PricePerGram = 100m, MarketDepthGrams = 1000m, StockWeightGrams = 500m };
    private readonly ChemicalElement _silver = new() { Symbol = "Ag", PricePerGram = 1m, MarketDepthGrams = 1000m, StockWeightGrams = 500m };

    private DateTime Now => _clock.Now.UtcDateTime;

    [Fact]
    public async Task ACompletedOrder_MovesThePriceUp_LeavesAMarker_AndIsAnnounced()
    {
        var market = new InMemoryMarket(_gold, _silver);
        var order = HouseTrade.ForCompletedOrder(Guid.NewGuid(), Au, 10m);

        var outcome = await Settle(market).ExecuteAsync(order);

        outcome.Should().Be(Settlement.PriceMoved);
        _gold.PricePerGram.Should().Be(100.04m);
        market.Announced.Should().ContainSingle().Which.Should().Equal(new PriceChanged("Au", 100.04m, Now));
        market.Markers.Should().ContainSingle(marker => marker.OrderId == order.Id && marker.IsPriced && marker.Quantity == 10m);
    }

    [Fact]
    public async Task TheSameTradeAgain_ChangesNothing()
    {
        var market = new InMemoryMarket(_gold);
        var sale = HouseTrade.ForDeskSale(Guid.NewGuid(), Au, 10m);
        await Settle(market).ExecuteAsync(sale);

        var outcome = await Settle(market).ExecuteAsync(sale);

        outcome.Should().Be(Settlement.AlreadySettled);
        _gold.PricePerGram.Should().Be(99.96m);
        market.Announced.Should().ContainSingle();
        market.Markers.Should().ContainSingle();
    }

    [Fact]
    public async Task ATradeInAnElementTheCatalogueDoesNotHave_LeavesNoTrace()
    {
        var market = new InMemoryMarket(_gold);

        var outcome = await Settle(market).ExecuteAsync(HouseTrade.ForCompletedOrder(Guid.NewGuid(), ElementSymbol.Parse("Xx"), 10m));

        outcome.Should().Be(Settlement.UnknownElement);
        market.Announced.Should().BeEmpty();
        market.Markers.Should().BeEmpty();
    }

    [Fact]
    public async Task ATick_MovesEveryPrice_InOneMessageWithOneTime()
    {
        var market = new InMemoryMarket(_gold, _silver);

        var moved = await Tick(market, noise: 1.0).ExecuteAsync();

        moved.Should().Be(2);
        market.Announced.Should().ContainSingle().Which.Should().Equal(
            new PriceChanged("Au", 100.4m, Now),
            new PriceChanged("Ag", 1.004m, Now));
    }

    [Fact]
    public async Task ATick_PullsEachPriceTowardsItsOwnAnchor()
    {
        var market = new InMemoryMarket(_gold, _silver);

        await Tick(market, noise: 0.5, new() { ["Au"] = 200m }).ExecuteAsync();

        // +0.2% noise for both; gold is at half its anchor and gets 0.1% * ln 2 on top, silver has no anchor.
        _gold.PricePerGram.Should().Be(100.2693m);
        _silver.PricePerGram.Should().Be(1.002m);
    }

    [Fact]
    public async Task ATickThatMovesNothing_AnnouncesNothing()
    {
        var dust = new ChemicalElement { Symbol = "Cu", PricePerGram = MarketMaker.MinimumPrice };
        var market = new InMemoryMarket(dust);

        var moved = await Tick(market, noise: -1.0).ExecuteAsync();

        moved.Should().Be(0);
        market.Announced.Should().BeEmpty();
    }

    [Fact]
    public async Task AnnouncedLevels_ReachOnlyTheElementsTheyName_AndUnknownOnesAreSkipped()
    {
        var market = new InMemoryMarket(_gold, _silver);

        var changed = await new CopyStockLevels(market).ExecuteAsync(
            [new StockLevel(Au, 99_990m, 10m, version: 1), new StockLevel(ElementSymbol.Parse("Xx"), 1m, 0m, version: 1)]);

        changed.Should().Be(1);
        _gold.AvailableStock.Should().Be(99_980m);
        _silver.AvailableStock.Should().Be(500m);
    }

    [Fact]
    public async Task TheShelf_IsReadBeforeAnyElementIsLocked()
    {
        // A slow inventory-service must never hold the rows that trades and ticks wait for.
        var market = new InMemoryMarket(_gold, _silver);
        var inventory = new Shelf(new StockShelf(100_000m, [new StockLevel(Au, 7m, 0m, version: 3)]), whenRead: () =>
            market.Invoking(store => store.LockAllAsync(CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>());

        var changed = await new CopyStockShelf(inventory, market).ExecuteAsync();

        changed.Should().Be(2);
        _gold.AvailableStock.Should().Be(7m);
        _silver.AvailableStock.Should().Be(100_000m);
    }

    [Fact]
    public async Task AnUnreachableInventory_LeavesTheCopyAsItWas()
    {
        var market = new InMemoryMarket(_gold);
        var inventory = new Shelf(null, whenRead: () => Task.FromException(new HttpRequestException("connection refused")));

        var act = () => new CopyStockShelf(inventory, market).ExecuteAsync();

        await act.Should().ThrowAsync<HttpRequestException>();
        _gold.AvailableStock.Should().Be(500m);
    }

    private SettleHouseTrade Settle(InMemoryMarket market) => new(market, market, market, _clock);

    private TickMarket Tick(InMemoryMarket market, double noise, Dictionary<string, decimal>? anchors = null) =>
        new(market, market, new AnchorPrices(anchors ?? []), new FixedRandom(noise), _clock);

    /// <summary>Gives the random number that turns into <paramref name="noise"/> (-1 to 1).</summary>
    private sealed class FixedRandom(double noise) : Random
    {
        public override double NextDouble() => (noise + 1) / 2;
    }

    private sealed class Shelf(StockShelf? shelf, Func<Task> whenRead) : IInventoryShelf
    {
        public async Task<StockShelf> ReadAsync(CancellationToken ct)
        {
            await whenRead();
            return shelf!;
        }
    }
}
