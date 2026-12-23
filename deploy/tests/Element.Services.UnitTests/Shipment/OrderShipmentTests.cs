using System.Globalization;
using Element.Services.Shipment.Core.Domain;
using FluentAssertions;

namespace Element.Services.UnitTests.Shipment;

/// <summary>The rules of the shipment context, without a database, a broker or a clock.</summary>
public class OrderShipmentTests
{
    private static readonly DateTime Now = new(2026, 10, 22, 12, 0, 0, DateTimeKind.Utc);
    private static readonly CarrierLimit NoLimit = new(0m);

    private static PaidOrder Order(decimal grams = 25m) => new(Guid.NewGuid(), Guid.NewGuid(), "Au", grams);

    [Fact]
    public void AnOrderUnderTheCarrierLimit_ShipsAtOnce_UnderATrackingNumber()
    {
        var order = Order(grams: 99.9999m);

        var shipment = OrderShipment.Open(order, new CarrierLimit(100m), Now);

        shipment.Id.Should().NotBeEmpty();
        shipment.Order.Should().Be(order);
        shipment.OpenedAt.Should().Be(Now);
        shipment.Outcome.Status.Should().Be("Shipped");
        var shipped = shipment.Outcome.Should().BeOfType<ShipmentOutcome.Shipped>().Subject;
        shipped.TrackingNumber.Value.Should().MatchRegex("^TRK-[0-9A-F]{16}$");
        shipped.DispatchedAt.Should().Be(Now);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(250)]
    public void AnOrderFromTheCarrierLimitOn_IsRefused_AndSaysWhy(decimal grams)
    {
        var shipment = OrderShipment.Open(Order(grams), new CarrierLimit(100m), Now);

        shipment.Outcome.Status.Should().Be("Failed");
        shipment.Outcome.Should().Be(new ShipmentOutcome.Failed(
            $"Shipment rejected: quantity {grams.ToString(CultureInfo.InvariantCulture)}g exceeds carrier limit (100g)."));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void WithoutACarrierLimit_EveryOrderShips(decimal limit)
    {
        OrderShipment.Open(Order(grams: 1_000_000m), new CarrierLimit(limit), Now)
            .Outcome.Should().BeOfType<ShipmentOutcome.Shipped>();
    }

    [Fact]
    public void TheReason_ReadsTheSameInEveryCulture()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR"); // writes 1,5
        try
        {
            OrderShipment.Open(Order(grams: 2.25m), new CarrierLimit(1.5m), Now).Outcome.Should()
                .Be(new ShipmentOutcome.Failed("Shipment rejected: quantity 2.25g exceeds carrier limit (1.5g)."));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void OnlyAPaidOrderWithAnOwnerASymbolAndGrams_CanBeShipped()
    {
        var id = Guid.NewGuid();
        var customer = Guid.NewGuid();
        var notOrders = new Func<PaidOrder>[]
        {
            () => new PaidOrder(Guid.Empty, customer, "Au", 1m),
            () => new PaidOrder(id, Guid.Empty, "Au", 1m),
            () => new PaidOrder(id, customer, " ", 1m),
            () => new PaidOrder(id, customer, "Au", 0m),
            () => new PaidOrder(id, customer, "Au", -1m),
        };

        notOrders.Should().AllSatisfy(create => create.Should().Throw<ArgumentException>());
    }

    [Fact]
    public void TrackingNumbers_AreEqualByValue_AndNewOnesDoNotRepeat()
    {
        TrackingNumber.Issued("TRK-1").Should().Be(TrackingNumber.Issued("TRK-1"));
        Enumerable.Range(0, 1000).Select(_ => TrackingNumber.Generate()).Should().OnlyHaveUniqueItems();
    }
}
