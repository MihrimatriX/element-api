using System.Globalization;
using System.Text.RegularExpressions;
using Element.Science.Chemistry;
using FluentAssertions;
using Xunit.Abstractions;

namespace Element.Science.Tests.Chemistry;

/// <summary>Reading formulas: notation, charges, limits, error positions, and a cross-check against every compound in the snapshot.</summary>
public sealed class ChemicalFormulaTests(ITestOutputHelper output)
{
    internal static readonly ScienceData Data = Snapshots.Data;
    private static readonly HashSet<string> Symbols = [.. Data.Elements.Records.Select(element => element["symbol"]!.ToString())];

    internal static bool IsElement(string symbol) => Symbols.Contains(symbol);

    private static ChemicalFormula Parse(string text) => ChemicalFormula.Parse(text, IsElement);

    [Theory]
    [InlineData("H2O", "H2O", "H2O", 0)]
    [InlineData("CO", "CO", "CO", 0)]
    [InlineData("Co", "Co", "Co", 0)]
    [InlineData("Al2(SO4)3", "Al2(SO4)3", "Al2O12S3", 0)]
    [InlineData("(NH4)2SO4", "(NH4)2SO4", "H8N2O4S", 0)]
    [InlineData("K4[Fe(CN)6]", "K4[Fe(CN)6]", "C6FeK4N6", 0)]
    [InlineData("{[(CH3)2N]2C}2O", "{[(CH3)2N]2C}2O", "C10H24N4O", 0)]
    [InlineData("C2H5OH", "C2H5OH", "C2H6O", 0)]
    [InlineData("CuSO4·5H2O", "CuSO4.5H2O", "CuH10O9S", 0)]
    [InlineData("CuSO4.5H2O", "CuSO4.5H2O", "CuH10O9S", 0)]
    [InlineData("CuSO4*5H2O", "CuSO4.5H2O", "CuH10O9S", 0)]
    [InlineData(" CuSO₄ · 5 H₂O", "CuSO4.5H2O", "CuH10O9S", 0)]
    [InlineData("K2SO4·Al2(SO4)3·24H2O", "K2SO4.Al2(SO4)3.24H2O", "Al2H48K2O40S4", 0)]
    [InlineData("SO4^2-", "SO4^2-", "O4S", -2)]
    [InlineData("SO₄²⁻", "SO4^2-", "O4S", -2)]
    [InlineData("SO₄²−", "SO4^2-", "O4S", -2)]
    [InlineData("[Fe(CN)6]^4-", "[Fe(CN)6]^4-", "C6FeN6", -4)]
    [InlineData("NH4+", "NH4^+", "H4N", 1)]
    [InlineData("NH₄⁺", "NH4^+", "H4N", 1)]
    [InlineData("Na+", "Na+", "Na", 1)]
    [InlineData("Na^+", "Na+", "Na", 1)]
    [InlineData("Cl-", "Cl-", "Cl", -1)]
    [InlineData("Fe³⁺", "Fe^3+", "Fe", 3)]
    [InlineData("Hg₂²⁺", "Hg2^2+", "Hg2", 2)]
    [InlineData("O2^-", "O2^-", "O2", -1)]
    [InlineData("O₂-", "O2^-", "O2", -1)]
    [InlineData("Al(OH)4-", "Al(OH)4^-", "AlH4O4", -1)]
    [InlineData("C60-", "C60^-", "C60", -1)]
    public void Reads_the_usual_notations(string text, string normalized, string hill, int charge)
    {
        var formula = Parse(text);

        formula.Text.Should().Be(normalized);
        formula.Hill.Should().Be(hill);
        formula.Charge.Should().Be(charge);
        // The normalized text means the same when it is sent back.
        Parse(formula.Text).Should().BeEquivalentTo(formula);
    }

    [Theory]
    [InlineData("", "Position 1: found the end of the text")]
    [InlineData("h2o", "Position 1: found 'h'")]
    [InlineData("2H2O", "Position 1: found '2'")]
    [InlineData("NaXx2", "Position 3: 'Xx' is not an element symbol")]
    [InlineData("D2O", "Position 1: 'D' is an isotope of hydrogen, isotopes are not supported")]
    [InlineData("HTO", "Position 2: 'T' is an isotope of hydrogen")]
    [InlineData("C02", "Position 2: numbers start at 1 and have no leading zero (oxygen is the letter O)")]
    [InlineData("Fe0.95O", "Position 3: numbers start at 1")]
    [InlineData("Cu1.8S", "Position 3: '1.8' looks like a decimal number")]
    [InlineData("Cu1.85S", "Position 3: '1.85' looks like a decimal number")]
    [InlineData("K(NH4)1.05Cl", "Position 7: '1.05' looks like a decimal number")]
    [InlineData("Ca(OH", "Position 6: found the end of the text, expected ')' to close the '(' at position 3")]
    [InlineData("Ca(OH]2", "Position 6: found ']', expected ')' to close the '(' at position 3")]
    [InlineData("CaOH)2", "Position 5: found ')'")]
    [InlineData("Ca()2", "Position 4: found ')'")]
    [InlineData("CuSO4.", "Position 7: found the end of the text")]
    [InlineData("SO4^2", "Position 6: found the end of the text, expected the sign of the charge")]
    [InlineData("Fe^2 ", "Position 5: found a blank (a '+' in a URL arrives as a blank, send it as %2B)")]
    [InlineData("NH4 ", "Position 4: found a blank (a '+' in a URL arrives as a blank, send it as %2B)")]
    [InlineData("Fe^-2", "Position 5: found '2', expected the end of the formula")]
    [InlineData("Na+Cl", "Position 3: found '+'")]
    [InlineData("CH3-CH3", "Position 5: found 'C'")]
    [InlineData("Fe2+", "Position 4: 'Fe2+' can be read in two ways: write Fe^2+ or Fe2^+")]
    [InlineData("SO42-", "Position 5: 'SO42-' can be read in two ways: write SO4^2- or SO42^-")]
    [InlineData("[Fe(CN)6]4-", "Position 11: '[Fe(CN)6]4-' can be read in two ways: write [Fe(CN)6]^4- or [Fe(CN)6]4^-")]
    [InlineData("H😀", "Position 2: found character U+D83D")]
    [InlineData("С2H6", "Position 1: found character U+0421")] // Cyrillic С
    [InlineData("H1000001", "Position 2: numbers must not exceed 1000000")]
    [InlineData("H99999999999999999999", "Position 2: numbers must not exceed 1000000")]
    [InlineData("(H1000)1001", "Position 11: a formula must not hold more than 1000000 atoms")]
    [InlineData("((((((((H9999)9999)9999)9999)9999)9999)9999)9999)", "a formula must not hold more than 1000000 atoms")]
    public void Unreadable_formulas_name_the_position_and_the_reason(string text, string message)
    {
        var parse = () => Parse(text);

        parse.Should().Throw<FormatException>().Which.Message.Should().Contain(message);
    }

    [Theory]
    [InlineData("Cu1·8S", "Cu1.8S")] // the raised dot is a hydrate dot, whatever is before it
    [InlineData("Cu11.8S", "Cu11.8S")]
    [InlineData("Cu1 . 8S", "Cu1.8S")]
    [InlineData("MgO1.CO2", "MgO1.CO2")]
    public void A_count_of_one_is_refused_only_when_it_looks_like_a_decimal_number(string text, string normalized)
    {
        Parse(text).Text.Should().Be(normalized);
    }

    [Fact]
    public void Length_and_nesting_are_limited()
    {
        var sixteen = new string('(', 16) + "H" + new string(')', 16);
        Parse(sixteen).Hill.Should().Be("H");

        var nested = () => Parse("(" + sixteen + ")");
        nested.Should().Throw<FormatException>().WithMessage("*nested deeper than 16 levels*");
        var onlyBrackets = () => Parse(new string('(', 200));
        onlyBrackets.Should().Throw<FormatException>().WithMessage("*nested deeper than 16 levels*");
        var tooLong = () => Parse(new string('H', 201));
        tooLong.Should().Throw<FormatException>().WithMessage("*200 characters*");
    }

    [Fact]
    public void Random_text_either_parses_or_is_a_format_error()
    {
        const string alphabet = "HOCNaFeSl()[]{}.·*^+-−₂²⁺⁻0123459 e>=→xİ\0";
        var random = new Random(20261223);
        var readable = 0;
        for (var i = 0; i < 50_000; i++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(1, 14)).Select(_ => alphabet[random.Next(alphabet.Length)]));
            try
            {
                var formula = Parse(text);
                readable++;
                // "Cu1·8S" is written back with a plain dot, and that spelling is refused on purpose.
                if (!Regex.IsMatch(formula.Text, @"(?<!\d)1\.\d"))
                    Parse(formula.Text).Should().BeEquivalentTo(formula, "{0} was read as {1}", text, formula.Text);
            }
            catch (FormatException)
            {
                // The one allowed failure.
            }
        }

        readable.Should().BeGreaterThan(500);
    }

    [Fact]
    public void Every_snapshot_compound_parses_to_its_own_composition_and_mass()
    {
        var masses = Data.Elements.Records.ToDictionary(
            element => element["symbol"]!.ToString(),
            element => element["atomic_properties"]!["atomic_mass"]!.GetValue<decimal>());
        foreach (var compound in Data.Compounds.Records)
        {
            var slug = compound["slug"]!.ToString();
            var expected = compound["composition"]!.AsArray().ToDictionary(atom => atom!["symbol"]!.ToString(), atom => atom!["count"]!.GetValue<long>());

            var formula = Parse(compound["display_formula"]!.ToString());
            formula.Atoms.Should().BeEquivalentTo(expected, slug);
            Parse(compound["molecular_properties"]!["molecular_formula"]!.ToString()).Atoms.Should().BeEquivalentTo(expected, slug);

            var mass = formula.Atoms.Sum(atom => atom.Value * masses[atom.Key]);
            var reported = compound["molecular_properties"]!["molecular_weight_g_mol"]!.GetValue<decimal>();
            var relative = Math.Abs(mass - reported) / reported;
            if (relative > 0.0005m)
                output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{slug}: computed {mass}, snapshot {reported}"));
            // PubChem rounds some weights to whole units (PbO 223) and the snapshot's Li is 7, hence not tighter.
            relative.Should().BeLessThan(0.003m, slug);
        }
    }
}
