using Element.Services.Element.Core.Application.Ports;
using Element.Services.Element.Core.Domain;
using Element.Services.Element.Core.Entities;
using Element.Services.Element.Infrastructure;
using Element.Services.Element.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Element.Services.UnitTests.Element;

/// <summary>The catalogue's read queries on EF's in-memory database, and the snapshot that shares their answers.</summary>
public class EfElementRepositoryTests
{
    private static readonly ElementSymbol Au = ElementSymbol.Parse("au");
    private static readonly DateTime Now = new(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime DayStart = Now.AddHours(-24);

    private static ElementDbContext Db(string? name = null) =>
        new(new DbContextOptionsBuilder<ElementDbContext>().UseInMemoryDatabase(name ?? Guid.NewGuid().ToString()).Options);

    private static ServiceProvider Catalogue(string database, TimeProvider clock) => new ServiceCollection()
        .AddDbContext<ElementDbContext>(options => options.UseInMemoryDatabase(database))
        .AddLogging()
        .AddCatalogue()
        .AddSingleton(clock)
        .BuildServiceProvider();

    private static ChemicalElement Element(string symbol, int number) =>
        new() { Id = Guid.NewGuid(), Symbol = symbol, Name = symbol, AtomicNumber = number, PricePerGram = 1 };

    [Fact]
    public async Task TheSnapshot_IsOneReadForEveryRequest_UntilFiveSecondsHavePassed()
    {
        var database = Guid.NewGuid().ToString();
        var clock = new ManualClock();
        await using var services = Catalogue(database, clock);
        await using var db = Db(database);
        db.ChemicalElements.Add(Element("Au", 79));
        await db.SaveChangesAsync();
        var snapshot = services.GetRequiredService<ICatalogueSnapshot>();

        var first = await snapshot.ElementsAsync(CancellationToken.None);
        db.ChemicalElements.Add(Element("Ag", 47));
        await db.SaveChangesAsync();

        first.Elements.Should().ContainSingle();
        first.ReadAt.Should().Be(clock.Now.UtcDateTime);
        (await snapshot.ElementsAsync(CancellationToken.None)).Should().BeSameAs(first);
        clock.Advance(TimeSpan.FromSeconds(5));
        (await snapshot.ElementsAsync(CancellationToken.None)).Elements.Select(element => element.Symbol).Should().Equal("Ag", "Au");
    }

    [Fact]
    public async Task TheFiguresOfADay_CoverTheLast24Hours_ToTheMinute()
    {
        var database = Guid.NewGuid().ToString();
        var clock = new ManualClock();
        await using var services = Catalogue(database, clock);
        await using var db = Db(database);
        var gold = Element("Au", 79);
        db.ChemicalElements.Add(gold);
        foreach (var (hoursAgo, price, grams) in new[] { (24 + 1 / 60d, 1m, 10m), (24 - 1 / 60d, 5m, 2m), (1d, 3m, 0.5m) })
        {
            var at = clock.Now.UtcDateTime.AddHours(-hoursAgo);
            db.PriceHistories.Add(ElementPriceHistory.Of(new PriceChanged("Au", price, at)));
            db.TradeMarkers.Add(TradeMarker.For(HouseTrade.ForCompletedOrder(Guid.NewGuid(), Au, grams), gold, at));
        }

        await db.SaveChangesAsync();
        var snapshot = services.GetRequiredService<ICatalogueSnapshot>();

        var day = await snapshot.DayOfAsync(Au, CancellationToken.None);
        var openPrices = await snapshot.OpenPricesAsync(CancellationToken.None);

        (day.Open, day.High, day.Low, day.VolumeGrams).Should().Be((5m, 5m, 3m, 2.5m));
        openPrices.Should().Equal(new Dictionary<string, decimal> { ["Au"] = 5m });
    }

    [Theory]
    [InlineData(TradeMarkerStatus.Reserved, 0)]
    [InlineData(TradeMarkerStatus.Released, 0)]
    [InlineData(TradeMarkerStatus.Fulfilled, 3)]
    [InlineData(TradeMarkerStatus.Priced, 3)]
    [InlineData(TradeMarkerStatus.SoldPriced, 3)]
    public async Task ADaysVolume_CountsGramsThatWereTraded_NotGramsThatWereOnlyReserved(TradeMarkerStatus status, int counted)
    {
        await using var db = Db();
        var marker = TradeMarker.For(HouseTrade.ForCompletedOrder(Guid.NewGuid(), Au, 3m), Element("Au", 79), Now.AddHours(-1));
        // Reserved, Released and Fulfilled are only read from old rows; the code cannot make them any more.
        db.TradeMarkers.Add(marker).Property(row => row.Status).CurrentValue = status;
        await db.SaveChangesAsync();

        (await new EfElementRepository(db).DayAsync(Au, DayStart)).VolumeGrams.Should().Be(counted);
    }

    [Fact]
    public async Task ADay_CountsOnlyTheSymbolsOwnPricesInsideTheWindow()
    {
        await using var db = Db();
        void Add(string symbol, decimal price, double hoursAgo) => db.PriceHistories.Add(
            ElementPriceHistory.Of(new PriceChanged(symbol, price, Now.AddHours(-hoursAgo))));
        Add("Au", 1m, 30);   // before the window
        Add("Au", 9m, 10);
        Add("Au", 5m, 20);   // earliest in window
        Add("Au", 3m, 1);
        Add("Ag", 100m, 2);  // other symbol
        await db.SaveChangesAsync();

        var day = await new EfElementRepository(db).DayAsync(Au, DayStart);
        var empty = await new EfElementRepository(db).DayAsync(ElementSymbol.Parse("xx"), DayStart);

        (day.Open, day.High, day.Low).Should().Be((5m, 9m, 3m));
        // The sparkline shows the newest prices, oldest first, also from before the window.
        day.NewestPrices.Select(point => point.Price).Should().Equal(1m, 5m, 9m, 3m);
        (empty.Open, empty.High, empty.Low, empty.VolumeGrams).Should().Be((null, null, null, 0m));
        empty.NewestPrices.Should().BeEmpty();
    }

    [Fact]
    public async Task ADaysVolume_CountsCompletedOrdersAndDeskSalesInTheWindow()
    {
        await using var db = Db();
        void Add(HouseTrade trade, string symbol, double hoursAgo) =>
            db.TradeMarkers.Add(TradeMarker.For(trade, new ChemicalElement { Symbol = symbol }, Now.AddHours(-hoursAgo)));
        Add(HouseTrade.ForCompletedOrder(Guid.NewGuid(), Au, 2m), "Au", 1);
        Add(HouseTrade.ForDeskSale(Guid.NewGuid(), Au, 0.5m), "Au", 2);
        Add(HouseTrade.ForCompletedOrder(Guid.NewGuid(), Au, 7m), "Au", 30);   // before the window
        Add(HouseTrade.ForCompletedOrder(Guid.NewGuid(), Au, 100m), "Ag", 1);  // other symbol
        await db.SaveChangesAsync();

        (await new EfElementRepository(db).DayAsync(Au, DayStart)).VolumeGrams.Should().Be(2.5m);
    }

    [Fact]
    public async Task OpenPrices_AreTheOldestOnesInsideTheWindow_PerSymbol()
    {
        await using var db = Db();
        db.ChemicalElements.AddRange(Element("Au", 79), Element("Ag", 47));
        db.PriceHistories.AddRange(
            ElementPriceHistory.Of(new PriceChanged("Au", 1m, Now.AddHours(-25))),
            ElementPriceHistory.Of(new PriceChanged("Au", 2m, Now.AddHours(-23))),
            ElementPriceHistory.Of(new PriceChanged("Au", 3m, Now.AddHours(-1))));
        await db.SaveChangesAsync();

        var openPrices = await new EfElementRepository(db).OpenPricesAsync(DayStart);

        openPrices.Should().ContainSingle().Which.Should().Be(KeyValuePair.Create("Au", 2m));
    }
}
