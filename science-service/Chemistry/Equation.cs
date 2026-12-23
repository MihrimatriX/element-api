using System.Numerics;
using System.Text.RegularExpressions;

namespace Element.Science.Chemistry;

/// <summary>One side member of an equation: its formula, the coefficient the caller wrote (1 when none) and its state label ("(aq)" or "").</summary>
public sealed record Species(ChemicalFormula Formula, int WrittenCoefficient, string State);

/// <summary>A reaction equation and its balancing in exact integer arithmetic.</summary>
public sealed partial record Equation(IReadOnlyList<Species> Reactants, IReadOnlyList<Species> Products, bool HasBlankSeparator)
{
    private const int MaxLength = 500;
    private const int MaxSpecies = 20;
    private const int MaxCoefficient = 1_000_000_000;

    [GeneratedRegex(@"\G(?:<->|<=>|->|=>|=|→|⟶|⇌|↔)")]
    private static partial Regex Arrow();

    [GeneratedRegex(@"\G\+")]
    private static partial Regex Plus();

    /// <summary>
    /// Reads "Fe + O2 -> Fe2O3". Species may also be separated by blanks alone, because a '+' typed into a URL arrives as a blank.
    /// Throws <see cref="FormatException"/> with position and reason.
    /// </summary>
    public static Equation Parse(string text, Func<string, bool> isElement)
    {
        if (text.Length > MaxLength)
            throw new FormatException($"An equation must not exceed {MaxLength} characters.");

        var reader = new FormulaReader(text, isElement);
        List<Species> reactants = [], products = [];
        var side = reactants;
        var hasBlankSeparator = false;
        while (true)
        {
            reader.SkipBlanks();
            if (reactants.Count + products.Count == MaxSpecies)
                throw reader.Fail($"an equation must not hold more than {MaxSpecies} species");
            side.Add(ReadSpecies(reader));

            var hasBlank = reader.SkipBlanks();
            if (reader.AtEnd)
                break;
            if (reader.Take(Plus()) != null)
                continue;
            if (hasBlank && reader.AtSpecies)
                hasBlankSeparator = true;
            else if (side == reactants && reader.Take(Arrow()) != null)
                side = products;
            else
                throw reader.Unexpected(side == reactants ? "'+' or an arrow (->, =>, =, →, ⇌, <->)" : "'+' or the end of the equation");
        }

        if (side == reactants)
            throw reader.Unexpected("an arrow (->, =>, =, →, ⇌, <->) and the products");
        return new Equation(reactants, products, hasBlankSeparator);
    }

    /// <summary>True when the coefficients as written already conserve every element and the charge.</summary>
    public bool IsBalancedAsWritten => ConservationRows().All(row =>
        row.Zip(Reactants.Concat(Products), (amount, species) => amount * species.WrittenCoefficient).Aggregate(BigInteger.Add).IsZero);

    /// <summary>Looks for the smallest whole-number coefficients.</summary>
    public BalanceResult Balance()
    {
        var species = Reactants.Concat(Products).Select(member => member.Formula.Text).ToArray();
        var rows = ConservationRows();

        var oneSided = ElementSymbols()
            .Where((_, index) => rows[index].All(amount => amount.Sign >= 0) || rows[index].All(amount => amount.Sign <= 0))
            .ToArray();
        if (oneSided.Length > 0)
            return new BalanceResult.Impossible($"These elements are on one side only: {string.Join(", ", oneSided)}.");

        var (pivotColumns, freeColumns) = Eliminate(rows, species.Length);
        if (freeColumns.Count == 0)
            return new BalanceResult.Impossible("No coefficients conserve every element and the charge. Look for a missing or mistyped species.");
        if (freeColumns.Count > 1)
            return new BalanceResult.Underdetermined(freeColumns.Count);

        // Each pivot row now reads pivot * x[pivotColumn] + rest * x[freeColumn] = 0.
        var free = freeColumns[0];
        var solution = new BigInteger[species.Length];
        solution[free] = pivotColumns.Select((column, row) => rows[row][column]).Aggregate(BigInteger.One, LeastCommonMultiple);
        for (var row = 0; row < pivotColumns.Count; row++)
            solution[pivotColumns[row]] = -rows[row][free] * solution[free] / rows[row][pivotColumns[row]];
        solution = DivideByCommonDivisor(solution);
        if (solution.Count(value => value.Sign < 0) > solution.Count(value => value.Sign > 0))
            solution = solution.Select(BigInteger.Negate).ToArray();

        string SpeciesWhere(int sign) => string.Join(", ", species.Where((_, index) => solution[index].Sign == sign));
        if (solution.Any(value => value.Sign < 0))
            return new BalanceResult.Impossible($"It only works with {SpeciesWhere(-1)} on the other side of the arrow.");
        if (solution.Any(value => value.IsZero))
            return new BalanceResult.Impossible($"It only works without {SpeciesWhere(0)}. Remove it, or add the species it reacts with or turns into.");
        if (solution.Max() > MaxCoefficient)
            return new BalanceResult.Impossible($"The smallest whole-number coefficients exceed {MaxCoefficient}.");

        var coefficients = solution.Select(value => (long)value).ToArray();
        return new BalanceResult.Balanced(
            Reactants.Zip(coefficients, (member, coefficient) => new BalancedSpecies(member, coefficient)).ToArray(),
            Products.Zip(coefficients[Reactants.Count..], (member, coefficient) => new BalancedSpecies(member, coefficient)).ToArray());
    }

    private static Species ReadSpecies(FormulaReader reader)
    {
        var coefficient = 1;
        if (reader.AtCount)
        {
            coefficient = reader.ReadCount();
            if (reader.Current is '.' or '/')
                throw reader.Fail("coefficients must be whole numbers");
            reader.SkipBlanks();
        }

        var formula = reader.Current == 'e' ? reader.ReadElectron() : reader.ReadFormula();
        return new Species(formula, coefficient, reader.Take(FormulaReader.StateLabel())?.Trim() ?? "");
    }

    /// <summary>Every element of the equation, in Hill order.</summary>
    public string[] ElementSymbols() =>
        ChemicalFormula.HillOrder(Reactants.Concat(Products).SelectMany(species => species.Formula.Atoms.Keys).Distinct()).ToArray();

    // One row per element plus one for the charge, one column per species; products count negative, so a balanced equation sums to zero.
    private BigInteger[][] ConservationRows()
    {
        BigInteger[] Row(Func<ChemicalFormula, long> amount) =>
            [.. Reactants.Select(species => new BigInteger(amount(species.Formula))), .. Products.Select(species => new BigInteger(-amount(species.Formula)))];

        return [.. ElementSymbols().Select(symbol => Row(formula => formula.Atoms.GetValueOrDefault(symbol))), Row(formula => formula.Charge)];
    }

    // Gauss-Jordan elimination in place, without fractions: rows are combined by cross-multiplication and kept small by their common divisor.
    private static (List<int> PivotColumns, List<int> FreeColumns) Eliminate(BigInteger[][] rows, int columnCount)
    {
        List<int> pivotColumns = [], freeColumns = [];
        for (var column = 0; column < columnCount; column++)
        {
            var target = pivotColumns.Count;
            var found = Array.FindIndex(rows, target, row => !row[column].IsZero);
            if (found < 0)
            {
                freeColumns.Add(column);
                continue;
            }

            (rows[target], rows[found]) = (rows[found], rows[target]);
            var pivotRow = rows[target];
            for (var index = 0; index < rows.Length; index++)
            {
                var factor = rows[index][column];
                if (index == target || factor.IsZero)
                    continue;
                rows[index] = DivideByCommonDivisor(
                    rows[index].Zip(pivotRow, (value, pivotValue) => value * pivotRow[column] - pivotValue * factor).ToArray());
            }

            pivotColumns.Add(column);
        }

        return (pivotColumns, freeColumns);
    }

    private static BigInteger LeastCommonMultiple(BigInteger a, BigInteger b) => BigInteger.Abs(a / BigInteger.GreatestCommonDivisor(a, b) * b);

    private static BigInteger[] DivideByCommonDivisor(BigInteger[] values)
    {
        var divisor = values.Aggregate(BigInteger.Zero, BigInteger.GreatestCommonDivisor);
        return divisor.IsZero ? values : values.Select(value => value / divisor).ToArray();
    }
}
