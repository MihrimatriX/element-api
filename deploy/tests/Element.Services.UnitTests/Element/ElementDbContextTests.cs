using Element.Services.Element.Core.Domain;
using Element.Services.Element.Infrastructure;
using Element.Services.Element.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Element.Services.UnitTests.Element;

public class ElementDbContextTests
{
    [Fact]
    public void Migrations_MatchTheModel()
    {
        // Migrations here are hand-written SQL; the snapshot must still follow the model so the next scaffold is clean.
        using var db = new ElementDbContext(new DbContextOptionsBuilder<ElementDbContext>()
            .UseNpgsql("Host=unused").Options);
        db.Database.HasPendingModelChanges().Should().BeFalse();
    }

    [Fact]
    public void AnchorPrices_AreEveryElementsSeededPrice_IncludingTheHandSetOnes()
    {
        using var services = new ServiceCollection().AddCatalogue().BuildServiceProvider();

        var anchors = services.GetRequiredService<AnchorPrices>();

        anchors.Of("H").Should().Be(9.0909m);  // the 10 / (Z + 0.1) rule most seeds follow
        anchors.Of("Au").Should().Be(75.25m);  // hand-set: a formula could not serve as the anchor
        anchors.Of("Xx").Should().BeNull();
    }

    [Fact]
    public void EverySeededElement_StartsWithAMarketAsDeepAsItsSeededStock()
    {
        // Prices were tuned for that depth; the stock column is overwritten with inventory-service's figures later.
        using var db = new ElementDbContext(new DbContextOptionsBuilder<ElementDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Database.EnsureCreated();

        var elements = db.ChemicalElements.ToList();

        elements.Should().HaveCount(118, "the predicted element 119 is seeded but hidden");
        elements.Should().OnlyContain(element => element.MarketDepthGrams == element.StockWeightGrams && element.MarketDepthGrams > 0);
    }
}
