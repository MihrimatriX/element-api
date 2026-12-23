using Element.Services.Element.Core.Domain;
using FluentAssertions;

namespace Element.Services.UnitTests.Element;

/// <summary>The numbers of the simulated market: price impact, quotes, the day's change and the spread they use.</summary>
public class MarketMakerTests
{
    [Fact]
    public void Quotes_LieTheSpreadBelowAndAboveTheLastPrice()
    {
        MarketMaker.Quotes(100m, Spread.FromSetting(0.008m)).Should().Be((99.2m, 100.8m));
        MarketMaker.Quotes(100m, Spread.FromSetting(0.05m)).Should().Be((95m, 105m));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-0.5)]
    public void ASpreadThatIsNotPositive_MeansTheDefault(decimal configured)
    {
        Spread.FromSetting(configured).Should().Be(Spread.Default);
        Spread.Default.Fraction.Should().Be(0.008m);
        default(Spread).Fraction.Should().Be(0.008m, "an uninitialised spread must not become a free trade");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1.5)]
    public void ASpreadOfOneOrMore_IsRefused_BecauseTheBidWouldBeZeroOrNegative(decimal configured)
    {
        var act = () => Spread.FromSetting(configured);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void NextLast_BuyIsCappedAt3Percent()
    {
        MarketMaker.NextLast(100m, 1000m, 100m, TradeSide.Buy).Should().Be(103m);
    }

    [Fact]
    public void NextLast_SellMovesDown()
    {
        MarketMaker.NextLast(100m, 10m, 1000m, TradeSide.Sell).Should().Be(99.96m);
    }

    [Fact]
    public void NextLast_NeverFallsBelowTheFloor()
    {
        MarketMaker.NextLast(MarketMaker.MinimumPrice, 1000m, 1m, TradeSide.Sell).Should().Be(MarketMaker.MinimumPrice);
    }

    [Fact]
    public void ChangePct_NullWhenNoHistory()
    {
        MarketMaker.ChangePct(100m, null).Should().BeNull();
        MarketMaker.ChangePct(110m, 100m).Should().Be(10m);
    }
}
