namespace Element.Science.Chemistry;

/// <summary>Atoms and charge of one formula. <paramref name="Text"/> is the formula as written, in ASCII and without blanks.</summary>
public sealed record ChemicalFormula(string Text, IReadOnlyDictionary<string, long> Atoms, int Charge)
{
    private const int MaxLength = 200;

    /// <summary>The first "4.5" of the text as written, when a dot that could be a decimal point was read as a hydrate dot; null when there is none.</summary>
    internal string? DotBetweenDigits { get; init; }

    /// <summary>Reads a formula such as Al2(SO4)3, CuSO4·5H2O or [Fe(CN)6]^4-. Throws <see cref="FormatException"/> with position and reason.</summary>
    public static ChemicalFormula Parse(string text, Func<string, bool> isElement)
    {
        if (text.Length > MaxLength)
            throw new FormatException($"A formula must not exceed {MaxLength} characters.");

        var reader = new FormulaReader(text, isElement);
        reader.SkipBlanks();
        var formula = reader.ReadFormula();
        if (!reader.AtEnd)
            throw reader.Unexpected("the end of the formula (a charge comes last: NH4+, Fe^2+, SO4^2-)");
        return formula;
    }

    /// <summary>Molecular formula in Hill order, without the charge.</summary>
    public string Hill => string.Concat(HillOrder(Atoms.Keys).Select(symbol => Atoms[symbol] == 1 ? symbol : symbol + Atoms[symbol]));

    /// <summary>C, then H, then the rest alphabetically; everything alphabetically when there is no carbon.</summary>
    public static IEnumerable<string> HillOrder(IEnumerable<string> symbols)
    {
        var all = symbols.ToArray();
        var hasCarbon = all.Contains("C");
        return all
            .OrderBy(symbol => !hasCarbon ? 0 : symbol switch { "C" => 0, "H" => 1, _ => 2 })
            .ThenBy(symbol => symbol, StringComparer.Ordinal);
    }
}
