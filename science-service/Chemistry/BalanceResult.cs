namespace Element.Science.Chemistry;

/// <summary>What balancing an equation found. The three cases in here are all there are.</summary>
public abstract record BalanceResult
{
    private BalanceResult()
    {
    }

    /// <summary>The smallest whole-number coefficients that conserve every element and the charge.</summary>
    public sealed record Balanced(IReadOnlyList<BalancedSpecies> Reactants, IReadOnlyList<BalancedSpecies> Products) : BalanceResult
    {
        /// <summary>The equation with its coefficients, "4 Fe + 3 O2 -> 2 Fe2O3". Can be parsed again.</summary>
        public string Text => $"{Side(Reactants)} -> {Side(Products)}";

        /// <summary>Charge of either side.</summary>
        public long Charge => Reactants.Sum(species => species.Coefficient * species.Species.Formula.Charge);

        /// <summary>Atoms of one element on either side.</summary>
        public long AtomsOf(string symbol) => Reactants.Sum(species => species.Coefficient * species.Species.Formula.Atoms.GetValueOrDefault(symbol));

        private static string Side(IEnumerable<BalancedSpecies> side) => string.Join(" + ", side.Select(species =>
            (species.Coefficient == 1 ? "" : species.Coefficient + " ") + species.Species.Formula.Text + species.Species.State));
    }

    /// <summary>No positive coefficients of a sensible size conserve everything. The reason names the elements or species in the way.</summary>
    public sealed record Impossible(string Reason) : BalanceResult;

    /// <summary>
    /// The conservation laws leave this many independent solutions, two or more, so they do not decide on one.
    /// Whether any combination of them is positive throughout is not known: both an equation that mixes two reactions and one that cannot happen end here.
    /// </summary>
    public sealed record Underdetermined(int IndependentSolutions) : BalanceResult;
}

/// <summary>A species of a balanced equation and how many of it react or form.</summary>
public sealed record BalancedSpecies(Species Species, long Coefficient);
