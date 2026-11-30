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

    private static ChemicalElement Gold(decimal price = 100m, decimal depth = 1000m) =>
        new() { Symbol = "Au", PricePerGram = price, MarketDepthGrams = depth };

    [Fact]
    public void RecordTrade_Buy_PushesPriceUp_AndReturnsTheHistoryPoint()
    {
        var gold = Gold();

        var point = gold.RecordTrade(10m, buy: true, Now);

        gold.PricePerGram.Should().Be(100.04m);
        point.ElementSymbol.Should().Be("Au");
        point.Price.Should().Be(100.04m);
        point.Timestamp.Should().Be(Now);
        point.Id.Should().NotBeEmpty();
    }

    [Fact]
    public void RecordTrade_Sell_PushesPriceDown()
    {
        var gold = Gold();

        gold.RecordTrade(10m, buy: false, Now);

        gold.PricePerGram.Should().Be(99.96m);
    }

    [Fact]
    public void RecordTrade_LargerThanTheMarketDepth_UsesTheTradeAsDepth_SoTheMoveIsCapped()
    {
        var gold = Gold(depth: 0m);

        gold.RecordTrade(500m, buy: true, Now);

        gold.PricePerGram.Should().Be(100m * (1 + MarketMaker.ImpactCap));
    }

    [Fact]
    public void RecordTrade_IgnoresTheCopiedStock_SoAStockCopyDoesNotChangeHowPricesMove()
    {
        var gold = Gold();
        gold.ApplyStockLevel(stockGrams: 100_000m, reservedGrams: 0m, version: 1);

        gold.RecordTrade(10m, buy: true, Now);

        gold.PricePerGram.Should().Be(100.04m);
    }

    [Fact]
    public void ApplyStockLevel_TakesANewerLevel()
    {
        var gold = Gold();
        gold.ApplyStockLevel(1000m, 0m, version: 3);

        var changed = gold.ApplyStockLevel(stockGrams: 990m, reservedGrams: 15.5m, version: 4);

        changed.Should().BeTrue();
        gold.StockWeightGrams.Should().Be(990m);
        gold.ReservedWeightGrams.Should().Be(15.5m);
        gold.AvailableStock.Should().Be(974.5m);
        gold.StockVersion.Should().Be(4);
    }

    [Fact]
    public void ApplyStockLevel_IgnoresALevelOlderThanTheCopy()
    {
        var gold = Gold();
        gold.ApplyStockLevel(990m, 10m, version: 4);

        var changed = gold.ApplyStockLevel(stockGrams: 1000m, reservedGrams: 0m, version: 3);

        changed.Should().BeFalse();
        gold.StockWeightGrams.Should().Be(990m);
        gold.ReservedWeightGrams.Should().Be(10m);
        gold.StockVersion.Should().Be(4);
    }

    [Fact]
    public void ApplyStockLevel_SameVersionAgain_ChangesNothing()
    {
        var gold = Gold();
        gold.ApplyStockLevel(990m, 10m, version: 4);

        gold.ApplyStockLevel(990m, 10m, version: 4).Should().BeFalse();
    }

    [Fact]
    public void ApplyStockLevel_VersionZero_ReplacesTheSeedOfACopyThatNeverReceivedALevel()
    {
        var gold = new ChemicalElement { Symbol = "Au", StockWeightGrams = 500m };

        var changed = gold.ApplyStockLevel(stockGrams: 100_000m, reservedGrams: 0m, version: 0);

        changed.Should().BeTrue();
        gold.StockWeightGrams.Should().Be(100_000m);
        gold.StockVersion.Should().Be(0);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(10, -1)]
    public void ApplyStockLevel_RejectsNegativeGrams(decimal stockGrams, decimal reservedGrams)
    {
        var gold = Gold();

        var act = () => gold.ApplyStockLevel(stockGrams, reservedGrams, version: 1);

        act.Should().Throw<ArgumentOutOfRangeException>();
        gold.StockVersion.Should().Be(0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void RecordTrade_RejectsNonPositiveGrams(decimal grams)
    {
        var gold = Gold();

        var act = () => gold.RecordTrade(grams, buy: true, Now);

        act.Should().Throw<ArgumentOutOfRangeException>();
        gold.PricePerGram.Should().Be(100m);
    }

    [Fact]
    public void Tick_MovesPriceByTheFraction_RoundedToFourDecimals()
    {
        var gold = Gold(price: 1.23456m);

        var point = gold.Tick(0.001m, Now);

        gold.PricePerGram.Should().Be(1.2358m);
        point!.Price.Should().Be(1.2358m);
    }

    [Fact]
    public void PullToward_PointsBackAtTheAnchor_AndIsSymmetricInRatio()
    {
        Gold(price: 100m).PullToward(anchorPrice: 100m, strength: 0.001m).Should().Be(0m);
        Gold(price: 50m).PullToward(100m, 0.001m).Should().BePositive();
        Gold(price: 200m).PullToward(100m, 0.001m).Should().BeNegative();
        // Twice too low and twice too high pull equally hard, in opposite directions.
        (Gold(price: 50m).PullToward(100m, 0.001m) + Gold(price: 200m).PullToward(100m, 0.001m)).Should().BeApproximately(0m, 1e-12m);
        // No anchor (an element missing from the seed) means no pull, not a crash.
        Gold(price: 50m).PullToward(0m, 0.001m).Should().Be(0m);
    }

    [Fact]
    public void RepeatedTicksWithOnlyThePull_BringADriftedPriceBackToTheAnchor()
    {
        var drifted = Gold(price: 7m);

        for (var tick = 0; tick < 400; tick++)
        {
            drifted.Tick(drifted.PullToward(anchorPrice: 75.25m, strength: 0.05m), Now);
        }

        drifted.PricePerGram.Should().BeApproximately(75.25m, 0.5m);
    }

    [Fact]
    public void Tick_ThatWouldReachTheFloor_IsSkipped()
    {
        var dust = Gold(price: MarketMaker.MinimumPrice);

        var point = dust.Tick(-0.004m, Now);

        point.Should().BeNull();
        dust.PricePerGram.Should().Be(MarketMaker.MinimumPrice);
    }
}
