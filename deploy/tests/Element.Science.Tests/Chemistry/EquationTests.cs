using System.Text.RegularExpressions;
using Element.Science.Chemistry;
using FluentAssertions;

namespace Element.Science.Tests.Chemistry;

/// <summary>
/// Reading and balancing equations. Conservation is recounted from the balanced text by <see cref="Recount"/>,
/// which shares no code with the service: it expands brackets by rewriting the text and then counts symbols.
/// </summary>
public sealed partial class EquationTests
{
    private static Equation Parse(string text) => Equation.Parse(text, ChemicalFormulaTests.IsElement);

    [Theory]
    [InlineData("Fe + O2 -> Fe2O3", "4,3,2")]
    [InlineData("C6H12O6 + O2 -> CO2 + H2O", "1,6,6,6")]
    [InlineData("C8H18 + O2 = CO2 + H2O", "2,25,16,18")]
    [InlineData("Al + CuSO4 => Al2(SO4)3 + Cu", "2,3,1,3")]
    [InlineData("FeS2 + O2 → Fe2O3 + SO2", "4,11,2,8")]
    [InlineData("N2 + H2 ⇌ NH3", "1,3,2")]
    [InlineData("N2O4 <-> NO2", "1,2")]
    [InlineData("CuSO4·5H2O -> CuSO4 + H2O", "1,1,5")]
    [InlineData("Ca3(PO4)2 + SiO2 + C -> CaSiO3 + P4 + CO", "2,6,10,6,1,10")]
    [InlineData("Cu + HNO3 -> Cu(NO3)2 + NO + H2O", "3,8,3,2,4")]
    [InlineData("KMnO4 + HCl -> KCl + MnCl2 + H2O + Cl2", "2,16,2,2,8,5")]
    [InlineData("K2Cr2O7 + HCl -> KCl + CrCl3 + H2O + Cl2", "1,14,2,2,7,3")]
    [InlineData("K4Fe(CN)6 + H2SO4 + H2O -> K2SO4 + FeSO4 + (NH4)2SO4 + CO", "1,6,6,2,1,3,6")]
    [InlineData("[Cr(N2H4CO)6]4[Cr(CN)6]3 + KMnO4 + H2SO4 -> K2Cr2O7 + MnSO4 + CO2 + KNO3 + K2SO4 + H2O", "10,1176,1399,35,1176,420,660,223,1879")]
    [InlineData("Na+ + Cl- -> NaCl", "1,1,1")]
    [InlineData("MnO4^- + Fe^2+ + H+ -> Mn^2+ + Fe^3+ + H2O", "1,5,8,1,5,4")]
    [InlineData("Cr2O7^2- + Fe^2+ + H+ -> Cr^3+ + Fe^3+ + H2O", "1,6,14,2,6,7")]
    [InlineData("MnO4^- + C2O4^2- + H+ -> Mn^2+ + CO2 + H2O", "2,5,16,2,10,8")]
    [InlineData("Cr2O7^2- + H+ + e- -> Cr^3+ + H2O", "1,14,6,2,7")]
    [InlineData("MnO4- + H2O + e- -> MnO2 + OH-", "1,2,3,1,4")]
    [InlineData("P4 + OH- + H2O -> PH3 + H2PO2^-", "1,3,3,1,3")]
    [InlineData("Cl2 + OH- -> Cl- + ClO3^- + H2O", "3,6,5,1,3")]
    [InlineData("Zn + NO3^- + H+ -> Zn^2+ + NH4^+ + H2O", "4,1,10,4,1,3")]
    [InlineData("S2O3^2- + I2 -> S4O6^2- + I-", "2,1,1,2")]
    [InlineData("Fe³⁺ + e⁻ → Fe²⁺", "1,1,1")]
    [InlineData("C2952H4664N812O832S8Fe4 + O2 -> CO2 + H2O + N2 + SO2 + Fe2O3", "1,3713,2952,2332,406,8,2")]
    public void Finds_the_textbook_coefficients(string text, string expected)
    {
        var balanced = Parse(text).Balance().Should().BeOfType<BalanceResult.Balanced>().Subject;

        string.Join(",", Coefficients(balanced)).Should().Be(expected);
        AssertConserved(balanced);
    }

    [Theory]
    [InlineData("Fe+O2->Fe2O3", "Fe|O2|Fe2O3")]
    [InlineData("2 Fe + 3O2 -> 1 Fe2O3", "Fe|O2|Fe2O3")]
    [InlineData("Na++Cl-->NaCl", "Na+|Cl-|NaCl")]
    [InlineData("Fe^2++Ce^4+->Fe^3++Ce^3+", "Fe^2+|Ce^4+|Fe^3+|Ce^3+")]
    [InlineData("Ag+(aq) + Cl-(aq) -> AgCl(s)", "Ag+(aq)|Cl-(aq)|AgCl(s)")]
    [InlineData("H2 (g) + O2 (g) -> H2O (l)", "H2(g)|O2(g)|H2O(l)")]
    [InlineData("CuO + (NH4)2S -> CuS + NH3 + H2O", "CuO|(NH4)2S|CuS|NH3|H2O")]
    [InlineData("CuO+(NH4)2S->CuS", "CuO|(NH4)2S|CuS")]
    [InlineData("H2+Cl2->HCl", "H2|Cl2|HCl")]
    // A '+' typed into a URL arrives as a blank.
    [InlineData("Fe   O2 -> Fe2O3", "Fe|O2|Fe2O3")]
    [InlineData("4 Fe 3 O2 -> 2 Fe2O3", "Fe|O2|Fe2O3")]
    [InlineData("Fe O2->Fe2O3", "Fe|O2|Fe2O3")]
    // An attached '+' before a blank is the charge.
    [InlineData("Na+ Cl- -> NaCl", "Na+|Cl-|NaCl")]
    public void Tells_separators_charges_labels_and_coefficients_apart(string text, string species)
    {
        var equation = Parse(text);

        string.Join("|", equation.Reactants.Concat(equation.Products).Select(item => item.Formula.Text + item.State)).Should().Be(species);
    }

    [Theory]
    [InlineData("4 Fe + 3 O2 -> 2 Fe2O3", true)]
    [InlineData("8 Fe + 6 O2 -> 4 Fe2O3", true)]
    [InlineData("Fe + O2 -> Fe2O3", false)]
    [InlineData("Fe^3+ + Cu -> Fe^2+ + Cu^2+", false)] // atoms match, charge does not
    [InlineData("2 Fe^3+ + Cu -> 2 Fe^2+ + Cu^2+", true)]
    public void Knows_when_the_equation_was_already_balanced(string text, bool balanced) =>
        Parse(text).IsBalancedAsWritten.Should().Be(balanced);

    [Theory]
    [InlineData("Fe + O2 -> Cu", "on one side only: Cu, Fe, O.")]
    [InlineData("Fe -> Fe + O2", "on one side only: O.")]
    [InlineData("Fe^2+ -> Fe^3+", "No coefficients conserve")]
    [InlineData("Na + Cl- -> NaCl", "No coefficients conserve")]
    [InlineData("H2O + CO2 -> CH4", "on one side only: O.")]
    [InlineData("FeO + Fe3O4 -> Fe2O3", "It only works with FeO on the other side")]
    [InlineData("Na+ + H2 + O2 -> H2O + Na", "It only works without Na+, Na.")]
    public void Explains_why_an_equation_cannot_be_balanced(string text, string reason)
    {
        Parse(text).Balance().Should().BeOfType<BalanceResult.Impossible>().Which.Reason.Should().Contain(reason);
    }

    [Theory]
    [InlineData("H2 + O2 + Fe -> H2O + Fe")]
    [InlineData("KMnO4 + H2O2 + H2SO4 -> MnSO4 + K2SO4 + O2 + H2O")]
    [InlineData("KClO3 + HCl -> KCl + ClO2 + Cl2 + H2O")]
    [InlineData("Fe + Fe + O2 -> Fe2O3")]
    [InlineData("CO -> CO + CO2 + O2")] // and no mix of the two is positive throughout: more CO2 needs O2, it does not make it
    public void Several_independent_solutions_are_not_one_answer(string text)
    {
        Parse(text).Balance().Should().Be(new BalanceResult.Underdetermined(2));
    }

    [Theory]
    [InlineData("Fe + O2", "Position 8: found the end of the text, expected an arrow")]
    [InlineData("Fe + O2 ->", "Position 11: found the end of the text, expected an element symbol")]
    [InlineData("-> Fe", "Position 1: found '-', expected an element symbol")]
    [InlineData("Fe + + O2 -> Fe2O3", "Position 6: found '+', expected an element symbol")]
    [InlineData("A -> B -> C", "Position 1: 'A' is not an element symbol")]
    [InlineData("O3 -> O2 -> O", "Position 10: found '-', expected '+' or the end of the equation")]
    [InlineData("H2 + 0.5 O2 -> H2O", "Position 6: numbers start at 1")]
    [InlineData("H2 + 1/2 O2 -> H2O", "Position 7: coefficients must be whole numbers")]
    [InlineData("2.5 O2 -> O3", "Position 2: coefficients must be whole numbers")]
    [InlineData("Fe2+ + Zn -> Fe + Zn^2+", "Position 4: 'Fe2+' can be read in two ways: write Fe^2+ or Fe2^+")]
    [InlineData("Fe^3+ + e -> Fe^2+", "Position 9: the electron is written e-")]
    [InlineData("Fe^2 Ce^4 -> Fe^3 Ce^3 ", "Position 5: found a blank (a '+' in a URL arrives as a blank, send it as %2B)")]
    [InlineData("H2 | O2 -> H2O", "Position 4: found '|', expected '+' or an arrow")]
    public void Unreadable_equations_name_the_position_and_the_reason(string text, string message)
    {
        var parse = () => Parse(text);

        parse.Should().Throw<FormatException>().Which.Message.Should().Contain(message);
    }

    [Fact]
    public void Length_and_species_count_are_limited()
    {
        var twenty = string.Join("+", Enumerable.Repeat("H2", 19)) + "->H";
        Parse(twenty).Balance().Should().Be(new BalanceResult.Underdetermined(19));

        var tooMany = () => Parse("H2+" + twenty);
        tooMany.Should().Throw<FormatException>().WithMessage("*more than 20 species*");
        var tooLong = () => Parse(new string('H', 501));
        tooLong.Should().Throw<FormatException>().WithMessage("*500 characters*");
    }

    [Fact]
    public void Coefficients_beyond_the_limit_are_refused_not_overflowed()
    {
        // Coprime counts: the smallest solution is their product, about 10^30.
        var result = Parse("Fe999983 + Cu999979 + Zn999961 + Ag999959 + Au999953 -> FeCuZnAgAu").Balance();

        result.Should().BeOfType<BalanceResult.Impossible>().Which.Reason.Should().Contain("exceed 1000000000");
    }

    [Fact]
    public void Random_equations_never_fail_and_every_answer_is_conserved()
    {
        string[] pool = ["H2", "O2", "H2O", "H+", "OH-", "e-", "Fe", "Fe^2+", "Fe^3+", "Fe2O3", "Fe3O4", "Cu", "Cu^2+", "CO", "CO2", "CH4", "C2H5OH", "MnO4^-", "Mn^2+", "MnO2", "Cl2", "Cl-", "HCl", "(NH4)2SO4", "NH3", "NO3^-", "NO", "SO4^2-", "SO2", "H2SO4", "K4[Fe(CN)6]", "K+", "KCl"];
        var random = new Random(20261223);
        var solved = 0;
        for (var i = 0; i < 20_000; i++)
        {
            var species = random.GetItems(pool, random.Next(2, 9));
            var split = random.Next(1, species.Length);
            var equation = Parse(string.Join(" + ", species[..split]) + " -> " + string.Join(" + ", species[split..]));

            var result = equation.Balance();
            if (result is not BalanceResult.Balanced balanced)
            {
                if (result is BalanceResult.Impossible impossible)
                    impossible.Reason.Should().NotBeEmpty();
                else
                    result.Should().BeOfType<BalanceResult.Underdetermined>().Which.IndependentSolutions.Should().BeGreaterThan(1);
                continue;
            }

            Coefficients(balanced).Should().OnlyContain(value => value > 0);
            Coefficients(balanced).Aggregate(GreatestCommonDivisor).Should().Be(1);
            AssertConserved(balanced);
            solved++;
        }

        solved.Should().BeGreaterThan(50);
    }

    [Fact]
    public void Random_text_is_answered_or_is_a_format_error()
    {
        string[] pool = ["H", "O", "H", "O", "H2", "O2", "Fe", "e-", "2", "3", "+", "+", " + ", " ", "-", "^", "=", "(", ")", "(aq)", "[", "]", ".", "²", "⁺"];
        var random = new Random(20261223);
        var readable = 0;
        for (var i = 0; i < 50_000; i++)
        {
            var text = string.Concat(random.GetItems(pool, random.Next(1, 7))) + "->" + string.Concat(random.GetItems(pool, random.Next(1, 7)));
            try
            {
                Parse(text).Balance();
                readable++;
            }
            catch (FormatException)
            {
                // The one allowed failure.
            }
        }

        readable.Should().BeGreaterThan(500);
    }

    private static long GreatestCommonDivisor(long a, long b) => b == 0 ? a : GreatestCommonDivisor(b, a % b);

    private static IEnumerable<long> Coefficients(BalanceResult.Balanced balanced) =>
        balanced.Reactants.Concat(balanced.Products).Select(species => species.Coefficient);

    private static void AssertConserved(BalanceResult.Balanced balanced)
    {
        var totals = new Dictionary<string, long>();
        foreach (var (side, sign) in new[] { (balanced.Reactants, 1), (balanced.Products, -1) })
        {
            foreach (var (species, coefficient) in side)
            {
                foreach (var (key, count) in Recount(species.Formula.Text))
                    totals[key] = totals.GetValueOrDefault(key) + sign * coefficient * count;
            }
        }

        totals.Should().OnlyContain(total => total.Value == 0, balanced.Text);
    }

    // "Al2(SO4)3" -> "Al2" + "SO4SO4SO4" -> counts per symbol; the charge is counted under "charge".
    internal static Dictionary<string, long> Recount(string text)
    {
        var totals = new Dictionary<string, long>();
        var charge = Charge().Match(text);
        if (charge.Success)
        {
            var size = charge.Groups[1].Value == "" ? 1 : long.Parse(charge.Groups[1].Value);
            totals["charge"] = charge.Groups[2].Value == "+" ? size : -size;
            text = text[..charge.Index];
        }

        if (text == "e")
            return totals;

        text = string.Concat(text.Split('.').Select(part => part.TrimStart("0123456789".ToCharArray()) is var rest && rest.Length < part.Length
            ? string.Concat(Enumerable.Repeat(rest, int.Parse(part[..^rest.Length])))
            : part));
        while (InnermostBracket().IsMatch(text))
            text = InnermostBracket().Replace(text, match => string.Concat(Enumerable.Repeat(
                match.Groups[1].Value, match.Groups[2].Value == "" ? 1 : int.Parse(match.Groups[2].Value))));
        foreach (Match atom in Atom().Matches(text))
            totals[atom.Groups[1].Value] = totals.GetValueOrDefault(atom.Groups[1].Value) + (atom.Groups[2].Value == "" ? 1 : long.Parse(atom.Groups[2].Value));
        return totals;
    }

    [GeneratedRegex(@"(?:\^(\d*))?([+-])$")]
    private static partial Regex Charge();

    [GeneratedRegex(@"[(\[{]([^()\[\]{}]*)[)\]}](\d*)")]
    private static partial Regex InnermostBracket();

    [GeneratedRegex(@"([A-Z][a-z]?)(\d*)")]
    private static partial Regex Atom();
}
