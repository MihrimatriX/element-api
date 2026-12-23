using Element.Services.Shipment.Core.Application;
using Element.Services.Shipment.Core.Domain;
using FluentAssertions;

namespace Element.Services.UnitTests.Shipment;

/// <summary>The use case on a store in memory.</summary>
public class ShipmentServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
    private readonly FakeShipments _shipments = new();

    [Fact]
    public async Task Ship_ANewOrder_StoresItsShipment_OpenedNow()
    {
        var request = Request();

        var outcome = await Service().ShipAsync(request, default);

        var shipment = _shipments.Stored.Should().ContainSingle().Subject;
        shipment.Outcome.Should().BeSameAs(outcome);
        shipment.Order.Should().Be(request.ToPaidOrder());
        shipment.OpenedAt.Should().Be(Now.UtcDateTime);
    }

    [Fact]
    public async Task Ship_TheSameOrderAgain_GivesTheFirstDecision_EvenWhenTheLimitChangedMeanwhile()
    {
        var request = Request();
        var first = await Service(limitGrams: 0m).ShipAsync(request, default);

        var second = await Service(limitGrams: 1m).ShipAsync(request, default);

        second.Should().BeSameAs(first);
        _shipments.Stored.Should().ContainSingle();
    }

    [Theory]
    [InlineData("demo")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task Ship_ForNobody_IsRefused_AndNothingIsStored(string? customerId)
    {
        var request = Request() with { CustomerId = customerId! };

        await Service().Invoking(service => service.ShipAsync(request, default)).Should().ThrowAsync<ArgumentException>();

        _shipments.Stored.Should().BeEmpty();
    }

    private ShipmentService Service(decimal limitGrams = 0m) =>
        new(_shipments, new CarrierLimit(limitGrams), new FixedClock(Now));

    private static ShipmentRequest Request() => new(Guid.NewGuid(), Guid.NewGuid().ToString(), "Au", 25m);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
