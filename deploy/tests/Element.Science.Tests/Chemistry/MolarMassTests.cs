using Element.Science.Chemistry;
using FluentAssertions;

namespace Element.Science.Tests.Chemistry;

/// <summary>Masses, shares, conversions and notes, without the endpoint around them.</summary>
public sealed class MolarMassTests
{
    private static MolarMass Of(string formula) =>
        new(ChemicalFormula.Parse(formula, ChemicalFormulaTests.IsElement), Snapshots.Data.ChemicalElements);

    [Fact]
    public void Adds_up_the_atoms_in_hill_order()
    {
        var ethanol = Of("C2H5OH");

        ethanol.GramsPerMole.Should().Be(46.069);
        ethanol.AtomCount.Should().Be(9);
        ethanol.Composition.Select(share => (share.Element.Symbol, share.Count, share.Mass, share.MassPercent, share.AtomPercent))
            .Should().Equal(("C", 2, 24.022, 52.1435, 22.2222), ("H", 6, 6.048, 13.1281, 66.6667), ("O", 1, 15.999, 34.7283, 11.1111));
        ethanol.Note.Should().BeNull();
    }

    [Fact]
    public void Grams_and_moles_are_two_ways_to_say_the_same_amount()
    {
        var water = Of("H2O");

        water.OfMoles(2).Should().Be(new SubstanceAmount(36.03, 2, 1.204428152e24));
        water.OfGrams(36.03).Should().Be(new SubstanceAmount(36.03, 2, 1.204428152e24));
        water.OfGrams(MolarMass.MaxAmount).Moles.Should().Be(5.550929781e10);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1.0000001e12)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void An_impossible_amount_is_not_converted(double amount)
    {
        MolarMass.IsAmount(amount).Should().BeFalse();
        var grams = () => Of("H2O").OfGrams(amount);
        var moles = () => Of("H2O").OfMoles(amount);

        grams.Should().Throw<ArgumentOutOfRangeException>();
        moles.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void A_note_says_everything_that_applies()
    {
        Of("K2SO4.Al2(SO4)3.24H2O").Note.Should().StartWith("The dot in '3.24' was read as a hydrate dot").And.NotContain("electrons");
        Of("TcO4^-").Note.Should().Be("The mass of the electrons gained or lost is ignored. Tc has no standard atomic weight: the mass of its isotope Tc-97 is used.");
    }

    [Fact]
    public void Elements_without_a_standard_atomic_weight_are_the_ones_without_a_stable_isotope()
    {
        // IUPAC table of standard atomic weights: brackets for these, a value for every other element, Bi, Th, Pa and U included.
        int[] withoutWeight = [43, 61, .. Enumerable.Range(84, 6), .. Enumerable.Range(93, 26)];

        Snapshots.Data.ChemicalElements.Values.Where(element => !element.HasStandardAtomicWeight).Select(element => element.AtomicNumber)
            .Should().Equal(withoutWeight);
    }

    [Fact]
    public void Known_compounds_have_the_same_atoms_and_no_charge()
    {
        IEnumerable<string> Slugs(string formula) => KnownCompounds
            .With(ChemicalFormula.Parse(formula, ChemicalFormulaTests.IsElement), Snapshots.Compounds.Records)
            .Select(compound => compound["slug"]!.ToString());

        Slugs("OH2").Should().Equal("h2o");
        Slugs("H2O2").Should().Equal("h2o2");
        Slugs("H2O^+").Should().BeEmpty();
        Slugs("H3O2").Should().BeEmpty();
        Slugs("H2").Should().BeEmpty("water has these atoms and one more");
    }
}
