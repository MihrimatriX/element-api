using Element.Science.Catalog;

namespace Element.Science.Chemistry;

/// <summary>The part of a formula that is one element. Mass is what all its atoms add to a mole, in grams.</summary>
public sealed record ElementShare(ChemicalElement Element, long Count, double Mass, double MassPercent, double AtomPercent);

/// <summary>One amount of a substance, said in three ways.</summary>
public sealed record SubstanceAmount(double Grams, double Moles, double Particles);

/// <summary>The mass of one mole of a formula, what it is made of, and the conversion between mass and amount.</summary>
public sealed class MolarMass
{
    /// <summary>Largest number of grams or moles that is converted.</summary>
    public const double MaxAmount = 1e12;

    private const double AvogadroConstant = 6.02214076e23; // exact by definition (SI, 2019)

    private readonly ChemicalFormula _formula;
    private readonly decimal _gramsPerMole;

    /// <summary>Adds up the atoms of <paramref name="formula"/>; <paramref name="elements"/> must know every symbol in it.</summary>
    public MolarMass(ChemicalFormula formula, IReadOnlyDictionary<string, ChemicalElement> elements)
    {
        _formula = formula;
        var parts = ChemicalFormula.HillOrder(formula.Atoms.Keys).Select(symbol => (Element: elements[symbol], Count: formula.Atoms[symbol])).ToArray();
        _gramsPerMole = parts.Sum(part => part.Count * part.Element.AtomicMass);
        AtomCount = parts.Sum(part => part.Count);
        Composition = parts.Select(part => new ElementShare(
            part.Element,
            part.Count,
            Rounded(part.Count * part.Element.AtomicMass),
            Rounded(part.Count * part.Element.AtomicMass / _gramsPerMole * 100),
            Rounded(100m * part.Count / AtomCount))).ToArray();
    }

    /// <summary>Grams per mole, to four decimals.</summary>
    public double GramsPerMole => Rounded(_gramsPerMole);

    /// <summary>Atoms in one formula unit.</summary>
    public long AtomCount { get; }

    /// <summary>The elements in Hill order; masses and percentages to four decimals.</summary>
    public IReadOnlyList<ElementShare> Composition { get; }

    /// <summary>What a reader has to know to trust the numbers; null when there is nothing to say.</summary>
    public string? Note
    {
        get
        {
            var notes = new List<string>();
            if (_formula.DotBetweenDigits is { } dot)
                notes.Add($"The dot in '{dot}' was read as a hydrate dot, which adds another part to the formula, not a decimal point.");
            if (_formula.Charge != 0)
                notes.Add("The mass of the electrons gained or lost is ignored.");
            notes.AddRange(Composition.Select(share => share.Element).Where(element => !element.HasStandardAtomicWeight).Select(element =>
                $"{element.Symbol} has no standard atomic weight: the mass of its isotope {element.Symbol}-{Math.Round(element.AtomicMass)} is used."));
            return notes.Count == 0 ? null : string.Join(" ", notes);
        }
    }

    /// <summary>True for a number of grams or moles that can be converted.</summary>
    public static bool IsAmount(double amount) => amount is > 0 and <= MaxAmount;

    /// <summary>This many grams of the substance.</summary>
    public SubstanceAmount OfGrams(double grams)
    {
        RequireAmount(grams);
        var moles = grams / (double)_gramsPerMole;
        return new SubstanceAmount(grams, SignificantDigits.Round(moles), Particles(moles));
    }

    /// <summary>This many moles of the substance.</summary>
    public SubstanceAmount OfMoles(double moles)
    {
        RequireAmount(moles);
        return new SubstanceAmount(SignificantDigits.Round(moles * (double)_gramsPerMole), moles, Particles(moles));
    }

    private static void RequireAmount(double amount)
    {
        if (!IsAmount(amount))
            throw new ArgumentOutOfRangeException(nameof(amount), amount, $"An amount is greater than 0 and at most {MaxAmount}.");
    }

    private static double Particles(double moles) => SignificantDigits.Round(moles * AvogadroConstant);

    // Through double, so 18.0150 is written as 18.015.
    private static double Rounded(decimal value) => (double)Math.Round(value, 4);
}
