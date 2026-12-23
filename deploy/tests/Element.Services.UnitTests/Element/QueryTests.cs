using Element.Services.Element.API.DTOs;
using Element.Services.Element.Core.Application;
using Element.Services.Element.Core.Application.Ports;
using Element.Services.Element.Core.Domain;
using Element.Services.Element.Core.Entities;
using FluentAssertions;
using Moq;

namespace Element.Services.UnitTests.Element;

/// <summary>What the API asks of the catalogue and the market: which answers are live, which are shared, and how pages are cut.</summary>
public class QueryTests
{
    private static ChemicalElement Element(string symbol, int number, decimal price, string category = "transition metal", int period = 5, int group = 11) => new()
    {
        Symbol = symbol,
        Name = symbol,
        AtomicNumber = number,
        PricePerGram = price,
        Category = category,
        Period = period,
        Group = group,
        StockWeightGrams = 10m,
        ReservedWeightGrams = 1m,
    };

    private static readonly ManualClock Clock = new();

    [Fact]
    public async Task TheTickersPrice_IsTheLiveOne_WhateverTheSharedCopySays()
    {
        // order-service and wallet-service price a trade from this answer.
        var reads = new FixedReads { Shared = [Element("Ag", 47, 1m)], Live = [Element("Ag", 47, 2m)], Day = new(1.6m, 1.9m, 1.5m, 12m, []) };

        var ticker = await Market(reads).TickerAsync("ag");

        ticker!.Last.Should().Be(2m);
        (ticker.Bid, ticker.Ask).Should().Be((1.984m, 2.016m));
        ticker.Change24hPct.Should().Be(25m);
        // The day was read before the price rose to 2; the high still includes the price shown next to it.
        (ticker.High24h, ticker.Low24h).Should().Be((2m, 1.5m));
        ticker.AvailableStock.Should().Be(9m);
        ticker.UpdatedAt.Should().Be(Clock.Now.UtcDateTime);
    }

    [Fact]
    public async Task ATickerWithoutHistory_ShowsTheLastPriceAsHighAndLow_AndNoChange()
    {
        var ticker = await Market(new FixedReads { Shared = [Element("Ag", 47, 2m)] }).TickerAsync("Ag");

        (ticker!.High24h, ticker.Low24h, ticker.Change24hPct).Should().Be((2m, 2m, null));
    }

    [Theory]
    [InlineData("xx")]
    [InlineData("\0")]
    [InlineData("not a symbol")]
    public async Task AnUnknownSymbol_HasNoTickerNoElementAndNoNeighbours_ButAnEmptyHistory(string symbol)
    {
        var reads = new FixedReads { Shared = [Element("Ag", 47, 2m)] };

        (await Market(reads).TickerAsync(symbol)).Should().BeNull();
        (await Catalogue(reads).FindAsync(symbol)).Should().BeNull();
        (await Catalogue(reads).NeighborsAsync(symbol)).Should().BeNull();
        (await Catalogue(reads).RelatedAsync(symbol, 6)).Should().BeNull();
        (await Catalogue(reads).HistoryAsync(symbol, 20)).Should().BeEmpty();
    }

    [Fact]
    public async Task TheBoard_HasARowPerElement_StampedWithTheMomentThePricesWereRead()
    {
        var reads = new FixedReads { Shared = [Element("Cu", 29, 3m), Element("Ag", 47, 2m)], OpenPrices = { ["Ag"] = 1m } };

        var board = await Market(reads).BoardAsync();

        board.Should().Equal(
            new BoardRow("Cu", 3m, null, 2.976m, 3.024m, 9m, "KREDI", "simulation", FixedReads.ReadAt),
            new BoardRow("Ag", 2m, 100m, 1.984m, 2.016m, 9m, "KREDI", "simulation", FixedReads.ReadAt));
    }

    [Fact]
    public async Task TheBoard_ReadsPricesAndOpeningPricesAtTheSameTime_SoASlowDatabaseCostsOneWait()
    {
        var elements = new TaskCompletionSource<ElementList>();
        var snapshot = new Mock<ICatalogueSnapshot>();
        snapshot.Setup(reads => reads.ElementsAsync(It.IsAny<CancellationToken>())).Returns(elements.Task);
        snapshot.Setup(reads => reads.OpenPricesAsync(It.IsAny<CancellationToken>()))
            .Callback(() => elements.SetResult(new ElementList([Element("Ag", 47, 2m)], FixedReads.ReadAt)))
            .ReturnsAsync(new Dictionary<string, decimal> { ["Ag"] = 1m });

        var board = await new MarketQueries(snapshot.Object, new FixedReads(), Spread.Default, Clock)
            .BoardAsync().WaitAsync(TimeSpan.FromSeconds(10));

        board.Should().ContainSingle().Which.Change24hPct.Should().Be(100m);
    }

    [Fact]
    public async Task Movers_AreTheLargestChangesInEitherDirection()
    {
        var reads = new FixedReads
        {
            Shared = [Element("Cu", 29, 101m), Element("Ag", 47, 60m), Element("Au", 79, 130m), Element("Pt", 78, 5m)],
            OpenPrices = { ["Cu"] = 100m, ["Ag"] = 100m, ["Au"] = 100m },
        };

        var movers = await Market(reads).MoversAsync(2);

        movers.Select(row => row.Symbol).Should().Equal("Ag", "Au");
        (await Market(reads).MoversAsync(50)).Should().HaveCount(3, "platinum has no known change");
    }

    [Fact]
    public async Task Comparison_KeepsTheCallersOrder_AndDropsWhatItDoesNotKnow()
    {
        var reads = new FixedReads { Shared = [Element("Cu", 29, 3m), Element("Ag", 47, 2m)] };

        var elements = await Catalogue(reads).ManyAsync(["AG", "\0", "xx", "cu"]);

        elements.Select(element => element.Symbol).Should().Equal("Ag", "Cu");
    }

    [Fact]
    public async Task ACategory_IsFoundByItsSlugInAnyCase_AndHoldsTheElementsThatNameIt()
    {
        var gases = new ElementCategory { Id = 7, Name = "noble gas", Slug = "noble-gas" };
        var reads = new FixedReads
        {
            Categories = [gases],
            Shared = [Element("He", 2, 1m, "Noble Gas"), Element("Og", 118, 1m, "unknown, predicted to be noble gas"), Element("Ne", 10, 1m, "noble gas")],
        };

        var category = await Catalogue(reads).FindCategoryAsync("NOBLE-GAS");

        category.Should().BeSameAs(gases);
        (await Catalogue(reads).FindCategoryAsync("noble gas")).Should().BeNull();
        (await Catalogue(reads).InCategoryAsync(gases)).Select(element => element.Symbol).Should().Equal("He", "Ne");
    }

    [Theory]
    [InlineData(1, 20, 1, 20, "1..20", null, 2)]
    [InlineData(3, 20, 3, 20, "41..45", 2, null)]
    [InlineData(-5, 0, 1, 20, "1..20", null, 2)]
    [InlineData(1, 5000, 1, 100, "1..45", null, null)]
    [InlineData(int.MaxValue, 100, int.MaxValue, 100, "", int.MaxValue - 1, null)]
    public void APage_IsCutFromTheList_AndLinksToItsNeighbours(int page, int size, int actualPage, int actualSize, string items, int? prev, int? next)
    {
        var request = new PageRequest(page, size);

        var cut = request.Cut(Enumerable.Range(1, 45).ToList(), item => item, target => $"p{target}", minPages: 1);

        (request.Page, request.PageSize).Should().Be((actualPage, actualSize));
        var results = cut.Results.ToList();
        (results.Count == 0 ? "" : $"{results[0]}..{results[^1]}").Should().Be(items);
        cut.Info.Prev.Should().Be(prev is null ? null : $"p{prev}");
        cut.Info.Next.Should().Be(next is null ? null : $"p{next}");
        cut.Info.Count.Should().Be(45);
    }

    [Fact]
    public void AnEmptyList_HasAsManyPagesAsTheEndpointPromised()
    {
        var request = new PageRequest(1, 20);

        request.Cut(Array.Empty<int>(), item => item, _ => "", minPages: 1).Info.Pages.Should().Be(1);
        request.Cut(Array.Empty<int>(), item => item, _ => "", minPages: 0).Info.Pages.Should().Be(0);
    }

    private static MarketQueries Market(FixedReads reads) => new(reads, reads, Spread.Default, Clock);

    private static CatalogueQueries Catalogue(FixedReads reads) => new(reads, reads);
}
