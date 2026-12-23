using Element.Services.Shipment.Core.Application;

namespace Element.Services.UnitTests.Shipment;

public class ShipmentSearchTests
{
    [Theory]
    [InlineData(0, 0, 1, 20)]
    [InlineData(-3, 101, 1, 20)]
    [InlineData(2, 100, 2, 100)]
    [InlineData(2, 1, 2, 1)]
    public void PageValuesOutOfRange_FallBackToTheDefaults(int page, int pageSize, int expectedPage, int expectedSize)
    {
        var search = new ShipmentSearch(null, null, null, null, page, pageSize);

        Assert.Equal((expectedPage, expectedSize), (search.Page, search.PageSize));
    }

    [Theory]
    [InlineData(1, 20, 0)]
    [InlineData(3, 20, 40)]
    [InlineData(int.MaxValue, 100, int.MaxValue)] // the product does not fit an int
    public void Offset_IsNeverNegative(int page, int pageSize, int expected) =>
        Assert.Equal(expected, new ShipmentSearch(null, null, null, null, page, pageSize).Offset);

    [Fact]
    public void BlankFilters_DoNotFilter()
    {
        var search = new ShipmentSearch(null, " ", "", "  ", 1, 20);

        Assert.Equal((null, null, null), (search.TrackingNumber, search.Status, search.Text));
        Assert.Equal("Au", new ShipmentSearch(null, null, null, " Au ", 1, 20).Text);
    }
}
