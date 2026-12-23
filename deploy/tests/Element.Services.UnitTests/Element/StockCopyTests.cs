using Element.Services.Element.Core.Domain;
using Element.Services.Element.Core.Entities;
using FluentAssertions;

namespace Element.Services.UnitTests.Element;

/// <summary>
/// The catalogue's stock copy: announced levels and whole-shelf reads from inventory-service land on the right
/// elements, and whichever arrives last, the newer level stays.
/// </summary>
public class StockCopyTests
{
    private const decimal DefaultStock = 100_000m;

    private static StockLevel Level(string symbol, decimal stock, decimal reserved, long version) =>
        new(ElementSymbol.Parse(symbol), stock, reserved, version);

    private static ChemicalElement Seeded(string symbol, decimal seedStock = 500m) =>
        new() { Symbol = symbol, StockWeightGrams = seedStock };

    [Fact]
    public void Apply_MatchesSymbolsWithoutRegardToCase_AndCountsTheChangedElements()
    {
        var gold = Seeded("Au");
        var silver = Seeded("Ag");

        // inventory-service stores symbols in upper case, the catalogue as written in the periodic table.
        var changed = StockCopy.Apply([gold, silver], [Level("AU", 99_990m, 10m, version: 1)]);

        changed.Should().Be(1);
        gold.StockWeightGrams.Should().Be(99_990m);
        gold.ReservedWeightGrams.Should().Be(10m);
        gold.StockVersion.Should().Be(1);
        silver.StockWeightGrams.Should().Be(500m);
    }

    [Fact]
    public void Apply_SkipsALevelForASymbolTheCatalogueDoesNotHave()
    {
        var gold = Seeded("Au");

        var changed = StockCopy.Apply([gold], [Level("XX", 1m, 0m, version: 7)]);

        changed.Should().Be(0);
        gold.StockVersion.Should().Be(0);
    }

    [Fact]
    public void Apply_LevelsOutOfOrder_KeepTheNewestOne()
    {
        var gold = Seeded("Au");

        // Reserve (version 1) and fulfil (version 2) of one order, delivered the wrong way round.
        var changed = StockCopy.Apply([gold],
        [
            Level("AU", 99_990m, 0m, version: 2),
            Level("AU", 100_000m, 10m, version: 1),
        ]);

        changed.Should().Be(1);
        gold.StockWeightGrams.Should().Be(99_990m);
        gold.ReservedWeightGrams.Should().Be(0m);
        gold.StockVersion.Should().Be(2);
    }

    [Fact]
    public void ApplyShelf_GivesListedSymbolsTheirLevel_AndEveryOtherElementTheDefault()
    {
        var gold = Seeded("Au");
        var silver = Seeded("Ag");
        var iron = Seeded("Fe");

        // AG has a row that never changed since the version column was added: version 0, but real figures.
        var changed = StockCopy.ApplyShelf([gold, silver, iron], new StockShelf(DefaultStock,
        [
            Level("AU", 99_990m, 10m, version: 5),
            Level("AG", 80_000m, 0m, version: 0),
        ]));

        changed.Should().Be(3);
        (gold.StockWeightGrams, gold.ReservedWeightGrams, gold.StockVersion).Should().Be((99_990m, 10m, 5));
        (silver.StockWeightGrams, silver.StockVersion).Should().Be((80_000m, 0));
        (iron.StockWeightGrams, iron.ReservedWeightGrams, iron.StockVersion).Should().Be((100_000m, 0m, 0));
    }

    [Fact]
    public void ApplyShelf_ReadBeforeANewerEventWasApplied_DoesNotUndoTheEvent()
    {
        var gold = Seeded("Au");
        var iron = Seeded("Fe");
        // Events that arrived between the HTTP read and its copy: Au moved on, Fe got its first row.
        gold.ApplyStockLevel(Level("Au", 99_980m, 0m, version: 6));
        iron.ApplyStockLevel(Level("Fe", 99_999m, 1m, version: 1));

        var changed = StockCopy.ApplyShelf([gold, iron], new StockShelf(DefaultStock, [Level("AU", 99_990m, 10m, version: 5)]));

        changed.Should().Be(0);
        (gold.StockWeightGrams, gold.StockVersion).Should().Be((99_980m, 6));
        (iron.StockWeightGrams, iron.ReservedWeightGrams, iron.StockVersion).Should().Be((99_999m, 1m, 1));
    }

    [Theory]
    [InlineData(-1, 0, 1)]
    [InlineData(10, -1, 1)]
    [InlineData(10, 0, -1)]
    public void ALevel_WithNegativeGramsOrVersion_DoesNotExist(decimal stock, decimal reserved, long version)
    {
        var act = () => Level("Au", stock, reserved, version);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void ApplyShelf_Twice_ChangesNothingTheSecondTime()
    {
        var gold = Seeded("Au");
        var iron = Seeded("Fe");
        var shelf = new StockShelf(DefaultStock, [Level("AU", 99_990m, 10m, version: 5)]);
        StockCopy.ApplyShelf([gold, iron], shelf);

        StockCopy.ApplyShelf([gold, iron], shelf).Should().Be(0);
    }
}
