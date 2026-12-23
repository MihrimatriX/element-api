using System.Globalization;
using Element.Services.Element.Core.Domain;
using Element.Services.Element.Core.Entities;
using FluentAssertions;

namespace Element.Services.UnitTests.Element;

/// <summary>A trade with the house, the symbol it names, and the marker that lets it move the price at most once.</summary>
public class TradeTests
{
    private static readonly DateTime Now = new(2026, 10, 22, 12, 0, 0, DateTimeKind.Utc);
    private static readonly ElementSymbol Au = ElementSymbol.Parse("Au");
    private static readonly ChemicalElement Gold = new() { Symbol = "Au", PricePerGram = 100m };

    [Theory]
    [InlineData("Au")]
    [InlineData(" au ")]
    [InlineData("AU")]
    public void ASymbol_IsTheSameInAnyCaseAndWithSpacesAround(string text)
    {
        ElementSymbol.Parse(text).Should().Be(Au);
        Gold.Is(ElementSymbol.Parse(text)).Should().BeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("Gold")]
    [InlineData("A1")]
    [InlineData("\0")]
    [InlineData("ış")]
    public void TextThatCannotBeASymbol_IsNotOne(string? text)
    {
        ElementSymbol.TryParse(text, out _).Should().BeFalse();
    }

    [Fact]
    public void ASymbol_IsReadTheSameOnATurkishServer()
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
        try
        {
            ElementSymbol.Parse("IN").Key.Should().Be("in");
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void ATrade_WithoutGrams_DoesNotExist(decimal grams)
    {
        ((Action)(() => HouseTrade.ForCompletedOrder(Guid.NewGuid(), Au, grams))).Should().Throw<ArgumentOutOfRangeException>();
        ((Action)(() => HouseTrade.ForDeskSale(Guid.NewGuid(), Au, grams))).Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void AMarker_RemembersTheTradeItIsFor_AndThatThePriceMoved()
    {
        var orderId = Guid.NewGuid();

        var marker = TradeMarker.For(HouseTrade.ForCompletedOrder(orderId, Au, 5m), Gold, Now);

        marker.OrderId.Should().Be(orderId);
        marker.ElementSymbol.Should().Be("Au", "the symbol is stored as the catalogue writes it, not as the message did");
        marker.Quantity.Should().Be(5m);
        marker.Status.Should().Be(TradeMarkerStatus.Priced);
        marker.CreatedAt.Should().Be(Now);
        marker.IsPriced.Should().BeTrue();
    }

    [Fact]
    public void ADeskSalesMarker_SaysThatItWasASale()
    {
        var marker = TradeMarker.For(HouseTrade.ForDeskSale(Guid.NewGuid(), Au, 2m), Gold, Now);

        marker.Status.Should().Be(TradeMarkerStatus.SoldPriced);
        marker.IsPriced.Should().BeTrue();
    }

    [Fact]
    public void AMarkerThatIsAlreadyPriced_CannotBePricedAgain()
    {
        var marker = TradeMarker.For(HouseTrade.ForCompletedOrder(Guid.NewGuid(), Au, 5m), Gold, Now);

        var act = () => marker.MarkPriced();

        act.Should().Throw<InvalidOperationException>();
    }
}
