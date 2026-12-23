using System.Text.Json.Nodes;
using Element.Science.Catalog;

namespace Element.Science.Chemistry;

/// <summary>Finds a formula among the compound records.</summary>
public static class KnownCompounds
{
    /// <summary>
    /// The compounds with the same atoms. Isomers share a composition, so there can be several.
    /// The snapshot holds neutral compounds only, so an ion is none of them.
    /// </summary>
    public static IEnumerable<JsonObject> With(ChemicalFormula formula, IEnumerable<JsonObject> compounds) =>
        formula.Charge != 0 ? [] : compounds.Where(compound => HasAtoms(formula, Composition.AtomsOf(compound)));

    private static bool HasAtoms(ChemicalFormula formula, IReadOnlyDictionary<string, long> atoms) =>
        atoms.Count == formula.Atoms.Count && atoms.All(atom => formula.Atoms.GetValueOrDefault(atom.Key) == atom.Value);
}
