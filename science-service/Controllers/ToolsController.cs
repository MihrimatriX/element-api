using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Serialization;
using Element.Science.Catalog;
using Element.Science.Chemistry;
using Element.Science.Http;
using Microsoft.AspNetCore.Mvc;

namespace Element.Science.Controllers;

/// <summary>
/// Chemistry calculations (v2) on top of the element snapshot: molar mass with composition, and equation balancing.
/// Unreadable input is a 400 with the position and reason; a readable equation without an answer is a 422.
/// </summary>
[ApiController]
[Route("api/v2/tools")]
public sealed class ToolsController(ScienceData data) : ControllerBase
{
    /// <summary>Molar mass, Hill formula and composition of a formula; with mass_g or moles also the conversion between them.</summary>
    [HttpGet("molar-mass"), HttpHead("molar-mass")]
    public IActionResult MolarMass() => ApiResult.Answer(Request, () =>
    {
        var input = Required("formula", "CuSO4.5H2O");
        ChemicalFormula formula;
        try
        {
            formula = ChemicalFormula.Parse(input, data.ChemicalElements.ContainsKey);
        }
        catch (FormatException error)
        {
            return ApiResult.Problem(Request, 400, "Invalid formula", error.Message);
        }

        var molarMass = new MolarMass(formula, data.ChemicalElements);
        return ApiResult.Json(new MolarMassAnswer(
            input,
            formula.Text,
            formula.Hill,
            formula.Charge,
            molarMass.GramsPerMole,
            molarMass.AtomCount,
            molarMass.Composition.Select(share => new CompositionPart(
                share.Element.Symbol, share.Element.AtomicNumber, share.Element.Names, share.Count, share.Element.AtomicMass,
                share.Mass, share.MassPercent, share.AtomPercent)),
            Convert(molarMass),
            KnownCompounds.With(formula, data.Compounds.Records).Select(KnownCompound.Of),
            molarMass.Note));
    });

    /// <summary>Smallest whole-number coefficients that conserve every element and the charge.</summary>
    [HttpGet("balance"), HttpHead("balance")]
    public IActionResult Balance() => ApiResult.Answer(Request, () =>
    {
        var input = Required("equation", "Fe %2B O2 -> Fe2O3");
        Equation equation;
        try
        {
            equation = Equation.Parse(input, data.ChemicalElements.ContainsKey);
        }
        catch (FormatException error)
        {
            return ApiResult.Problem(Request, 400, "Invalid equation", error.Message);
        }

        IActionResult Unanswerable(string title, string detail) => ApiResult.Problem(Request, 422, title, detail + (equation.HasBlankSeparator
            ? " Species separated by blanks alone were read as separated by '+': in a URL send the '+' of a charge as %2B."
            : ""));
        return equation.Balance() switch
        {
            BalanceResult.Balanced balanced => ApiResult.Json(new
            {
                Input = input,
                Balanced = balanced.Text,
                AlreadyBalanced = equation.IsBalancedAsWritten,
                Reactants = Coefficients(balanced.Reactants),
                Products = Coefficients(balanced.Products),
                Elements = equation.ElementSymbols().Select(symbol => new { Symbol = symbol, Count = balanced.AtomsOf(symbol) }),
                balanced.Charge,
            }),
            BalanceResult.Impossible impossible => Unanswerable("Equation cannot be balanced", impossible.Reason),
            BalanceResult.Underdetermined underdetermined => Unanswerable(
                "Equation has no unique solution",
                $"Conserving every element and the charge leaves {underdetermined.IndependentSolutions} independent solutions, " +
                "so there are many sets of coefficients that work, or no set at all in which every one is positive. " +
                "Split it into separate reactions, or remove a species that is listed twice."),
            var other => throw new UnreachableException($"{other.GetType().Name} is not a result this endpoint knows."),
        };
    });

    private string Required(string name, string example)
    {
        var text = QueryValues.FormulaText(Request, name);
        return string.IsNullOrWhiteSpace(text)
            ? throw new InvalidQueryException($"{name} is required, for example ?{name}={example}")
            : text;
    }

    private SubstanceConversion? Convert(MolarMass molarMass)
    {
        bool IsGiven(string name) => Request.Query[name].ToString() != "";
        if (IsGiven("mass_g") && IsGiven("moles"))
            throw new InvalidQueryException("Send either mass_g or moles, not both.");

        var amount = IsGiven("mass_g") ? molarMass.OfGrams(Amount("mass_g"))
            : IsGiven("moles") ? molarMass.OfMoles(Amount("moles"))
            : null;
        return amount == null ? null : new SubstanceConversion(amount.Grams, amount.Moles, amount.Particles);
    }

    private double Amount(string name) =>
        double.TryParse(Request.Query[name].ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var amount)
        && Chemistry.MolarMass.IsAmount(amount)
            ? amount
            : throw new InvalidQueryException($"{name} must be a number greater than 0 and at most {Chemistry.MolarMass.MaxAmount:0}, with a decimal point.");

    private static IEnumerable<object> Coefficients(IEnumerable<BalancedSpecies> side) =>
        side.Select(species => new { Formula = species.Species.Formula.Text, species.Coefficient });

    // Property order is the order in the answer. conversion is there only when the caller sent an amount; note always is.
    private sealed record MolarMassAnswer(
        string Input,
        string Formula,
        string HillFormula,
        int Charge,
        [property: JsonPropertyName("molar_mass_g_mol")] double MolarMass,
        long AtomCount,
        IEnumerable<CompositionPart> Composition,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SubstanceConversion? Conversion,
        IEnumerable<KnownCompound> KnownCompounds,
        string? Note);

    private sealed record CompositionPart(
        string Symbol,
        int AtomicNumber,
        LocalName Names,
        long Count,
        decimal AtomicMass,
        [property: JsonPropertyName("mass_g_mol")] double Mass,
        double MassPercent,
        double AtomPercent);

    private sealed record SubstanceConversion([property: JsonPropertyName("mass_g")] double Mass, double Moles, double Particles);
}
