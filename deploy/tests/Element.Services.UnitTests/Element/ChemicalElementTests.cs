using Element.Services.Element.Core.Domain;
using Element.Services.Element.Core.Entities;
using FluentAssertions;

namespace Element.Services.UnitTests.Element;

/// <summary>
/// Rules of the element aggregate: trades and simulator ticks move the last price, never below the floor, and
/// the stock is a copy that only takes levels not older than the one it holds.
/// </summary>
public class ChemicalElementTests
{
    private static readonly DateTime Now = new(2026, 10, 22, 12, 0, 0, DateTimeKind.Utc);
    private static readonly ElementSymbol Au = ElementSymbol.Parse("Au");

    private static ChemicalElement Gold(decimal price = 100m, decimal depth = 1000m) =>
        new() { Symbol = "Au", PricePerGram = price, MarketDepthGrams = depth };

    private static HouseTrade Bought(decimal grams) => HouseTrade.ForCompletedOrder(Guid.NewGuid(), Au, grams);

    private static HouseTrade Sold(decimal grams) => HouseTrade.ForDeskSale(Guid.NewGuid(), Au, grams);

    private static StockLevel Level(decimal stock, decimal reserved, long version) => new(Au, stock, reserved, version);

    [Fact]
    public void ACompletedOrder_PushesThePriceUp_AndSaysSo()
    {
        var gold = Gold();

        var change = gold.RecordTrade(Bought(10m), Now);

        gold.PricePerGram.Should().Be(100.04m);
        change.Should().Be(new PriceChanged("Au", 100.04m, Now));
    }

    [Fact]
    public void ADeskSale_PushesThePriceDown()
    {
        var gold = Gold();

        gold.RecordTrade(Sold(10m), Now);

        gold.PricePerGram.Should().Be(99.96m);
    }

    [Fact]
    public void ATradeLargerThanTheMarketDepth_CountsAsTheDepth_SoTheMoveIsCapped()
    {
        var gold = Gold(depth: 0m);

        gold.RecordTrade(Bought(500m), Now);

        gold.PricePerGram.Should().Be(100m * (1 + MarketMaker.ImpactCap));
    }

    [Fact]
    public void AStockCopy_DoesNotChangeHowPricesMove()
    {
        var gold = Gold();
        gold.ApplyStockLevel(Level(100_000m, 0m, version: 1));

        gold.RecordTrade(Bought(10m), Now);

        gold.PricePerGram.Should().Be(100.04m);
    }

    [Fact]
    public void AnotherElementsTradeOrStock_IsRefused_AndChangesNothing()
    {
        var gold = Gold();
        var silver = ElementSymbol.Parse("Ag");

        var trade = () => gold.RecordTrade(HouseTrade.ForCompletedOrder(Guid.NewGuid(), silver, 10m), Now);
        var level = () => gold.ApplyStockLevel(new StockLevel(silver, 1m, 0m, version: 9));

        trade.Should().Throw<ArgumentException>();
        level.Should().Throw<ArgumentException>();
        (gold.PricePerGram, gold.StockWeightGrams, gold.StockVersion).Should().Be((100m, 0m, 0L));
    }

    [Fact]
    public void ANewerStockLevel_ReplacesTheCopy()
    {
        var gold = Gold();
        gold.ApplyStockLevel(Level(1000m, 0m, version: 3));

        var changed = gold.ApplyStockLevel(Level(990m, 15.5m, version: 4));

        changed.Should().BeTrue();
        gold.StockWeightGrams.Should().Be(990m);
        gold.ReservedWeightGrams.Should().Be(15.5m);
        gold.AvailableStock.Should().Be(974.5m);
        gold.StockVersion.Should().Be(4);
    }

    [Fact]
    public void AStockLevelOlderThanTheCopy_IsIgnored()
    {
        var gold = Gold();
        gold.ApplyStockLevel(Level(990m, 10m, version: 4));

        var changed = gold.ApplyStockLevel(Level(1000m, 0m, version: 3));

        changed.Should().BeFalse();
        gold.StockWeightGrams.Should().Be(990m);
        gold.ReservedWeightGrams.Should().Be(10m);
        gold.StockVersion.Should().Be(4);
    }

    [Fact]
    public void TheSameStockLevelAgain_ChangesNothing()
    {
        var gold = Gold();
        gold.ApplyStockLevel(Level(990m, 10m, version: 4));

        gold.ApplyStockLevel(Level(990m, 10m, version: 4)).Should().BeFalse();
    }

    [Fact]
    public void AStockLevelOfVersionZero_ReplacesTheSeedOfACopyThatNeverReceivedOne()
    {
        var gold = new ChemicalElement { Symbol = "Au", StockWeightGrams = 500m };

        var changed = gold.ApplyStockLevel(Level(100_000m, 0m, version: 0));

        changed.Should().BeTrue();
        gold.StockWeightGrams.Should().Be(100_000m);
        gold.StockVersion.Should().Be(0);
    }

    [Fact]
    public void AnElement_CannotBeCreatedWithAPriceOrAStockThatMakesNoSense()
    {
        ((Action)(() => _ = new ChemicalElement { PricePerGram = 0m })).Should().Throw<ArgumentOutOfRangeException>();
        ((Action)(() => _ = new ChemicalElement { StockWeightGrams = -1m })).Should().Throw<ArgumentOutOfRangeException>();
        ((Action)(() => _ = new ChemicalElement { ReservedWeightGrams = -1m })).Should().Throw<ArgumentOutOfRangeException>();
        ((Action)(() => _ = new ChemicalElement { MarketDepthGrams = -1m })).Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(1, 100.4)]
    [InlineData(-1, 99.6)]
    [InlineData(0, 100)]
    [InlineData(0.5, 100.2)]
    public void ATick_MovesThePriceByTheNoise_AtMostFourTenthsOfAPercent(double noise, decimal expected)
    {
        var gold = Gold();

        var change = gold.Drift(anchorPrice: 100m, noise, Now);

        gold.PricePerGram.Should().Be(expected);
        change.Should().Be(new PriceChanged("Au", expected, Now));
    }

    [Theory]
    [InlineData(1.01)]
    [InlineData(-1.01)]
    [InlineData(double.NaN)]
    public void ATickWithMoreNoiseThanTheMarketAllows_IsRefused(double noise)
    {
        var gold = Gold();

        var act = () => gold.Drift(100m, noise, Now);

        act.Should().Throw<ArgumentOutOfRangeException>();
        gold.PricePerGram.Should().Be(100m);
    }

    [Fact]
    public void ATick_RoundsThePriceToFourDecimals()
    {
        var gold = Gold(price: 1.2346m);

        gold.Drift(anchorPrice: null, noise: 0.25, Now); // +0.1% = 1.2358346

        gold.PricePerGram.Should().Be(1.2358m);
    }

    [Fact]
    public void WithoutNoise_ATickPullsThePriceBackToItsAnchor_EquallyHardFromBothSides()
    {
        var atAnchor = Gold(price: 1000m);
        var half = Gold(price: 500m);
        var twice = Gold(price: 2000m);
        var withoutAnchor = Gold(price: 500m);

        atAnchor.Drift(1000m, noise: 0, Now);
        half.Drift(1000m, noise: 0, Now);
        twice.Drift(1000m, noise: 0, Now);
        withoutAnchor.Drift(anchorPrice: null, noise: 0, Now);

        atAnchor.PricePerGram.Should().Be(1000m);
        half.PricePerGram.Should().Be(500.3466m);   // 500 * (1 + 0.001 * ln 2)
        twice.PricePerGram.Should().Be(1998.6137m); // 2000 * (1 - 0.001 * ln 2)
        withoutAnchor.PricePerGram.Should().Be(500m);
    }

    [Fact]
    public void ADriftedPrice_ComesBackToItsAnchor()
    {
        var drifted = Gold(price: 7m);

        for (var tick = 0; tick < 8000; tick++)
        {
            drifted.Drift(75.25m, noise: 0, Now);
        }

        drifted.PricePerGram.Should().BeApproximately(75.25m, 0.5m);
    }

    [Fact]
    public void ATickThatWouldReachTheFloor_IsSkipped()
    {
        var dust = Gold(price: MarketMaker.MinimumPrice);

        var change = dust.Drift(anchorPrice: null, noise: -1, Now);

        change.Should().BeNull();
        dust.PricePerGram.Should().Be(MarketMaker.MinimumPrice);
    }

    [Theory]
    [InlineData(1, 1, "diatomic nonmetal", "s")]
    [InlineData(2, 18, "noble gas", "s")]
    [InlineData(13, 13, "post-transition metal", "p")]
    [InlineData(26, 8, "transition metal", "d")]
    [InlineData(57, 3, "lanthanide", "f")]
    [InlineData(118, 18, "noble gas", "p")]
    public void TheBlock_FollowsThePosition_WithHeliumAsTheException(int number, int group, string category, string expected)
    {
        var element = new ChemicalElement { AtomicNumber = number, Group = group, Category = category };

        element.ResolveBlock().Should().Be(expected);
    }
}
