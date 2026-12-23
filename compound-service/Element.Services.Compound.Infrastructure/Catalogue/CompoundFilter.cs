using Element.Services.Compound.Infrastructure.Entities;
using Element.Shared.Text;

namespace Element.Services.Compound.Infrastructure.Catalogue;

/// <summary>
/// What a caller is looking for: products of one parent element, of one kind, with one slug, and/or with a text in
/// their slug, formula, symbol or either name. Null or blank parts are ignored.
/// </summary>
public sealed record CompoundFilter(string? Element = null, string? Kind = null, string? Search = null, string? Slug = null)
{
    /// <summary>The products that match, ordered by parent symbol and then by slug.</summary>
    public IReadOnlyList<ChemicalCompound> Apply(IEnumerable<ChemicalCompound> compounds)
    {
        var term = string.IsNullOrWhiteSpace(Search) ? null : SearchText.Fold(Search.Trim());
        return compounds
            .Where(compound => IsUnsetOr(Element, compound.ElementSymbol)
                && IsUnsetOr(Kind, compound.Kind)
                && IsUnsetOr(Slug, compound.Slug))
            .Where(compound => term is null || HasText(compound, term))
            .OrderBy(compound => compound.ElementSymbol, StringComparer.Ordinal)
            .ThenBy(compound => compound.Slug, StringComparer.Ordinal)
            .ToList();
    }

    private static bool IsUnsetOr(string? wanted, string actual) =>
        string.IsNullOrWhiteSpace(wanted) || string.Equals(wanted.Trim(), actual, StringComparison.OrdinalIgnoreCase);

    // A lone accent folds to nothing, and every text contains nothing.
    private static bool HasText(ChemicalCompound compound, string term) =>
        term.Length > 0 && compound.SearchTexts.Any(text => text.Contains(term, StringComparison.Ordinal));
}
