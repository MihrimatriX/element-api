using System.Text.Json.Nodes;

namespace Element.Science.Catalog;

/// <summary>How well a search hit fits, best first.</summary>
public enum SearchMatch
{
    /// <summary>An identifier, a formula or a whole name.</summary>
    Exact,

    /// <summary>The start of a name, of a word in a name or of a formula.</summary>
    Prefix,

    /// <summary>Anywhere else: inside a word, or the words of the phrase apart from each other.</summary>
    Contains,
}

/// <summary>A record that holds every word of the phrase, and how well it fits.</summary>
public sealed record SearchHit(JsonObject Record, SearchMatch Match);

/// <summary>One search across elements and compounds.</summary>
public static class CatalogSearch
{
    /// <summary>
    /// The same records that q finds on the two lists, best match first. Inside a rank, records with the whole phrase in one field
    /// come before those with its words apart, then elements before compounds, and both keep their snapshot order.
    /// </summary>
    public static SearchHit[] Find(ScientificCatalog elements, ScientificCatalog compounds, SearchPhrase phrase) =>
        elements.Search(phrase).Concat(compounds.Search(phrase))
            .Select(record => Rank(record, phrase))
            .OrderBy(ranked => ranked.Hit.Match)
            .ThenByDescending(ranked => ranked.HasWholePhrase)
            .Select(ranked => ranked.Hit)
            .ToArray();

    private static (SearchHit Hit, bool HasWholePhrase) Rank(JsonObject record, SearchPhrase phrase)
    {
        var names = SearchText.Names(record).Select(SearchText.Fold).ToArray();
        var formulas = SearchText.Formulas(record).Select(SearchText.Fold).ToArray();
        string[] fields = [.. SearchText.Identifiers(record).Select(SearchText.Fold), .. names, .. formulas];

        var match = fields.Any(phrase.Is) ? SearchMatch.Exact
            : names.Any(phrase.BeginsAWordOf) || formulas.Any(phrase.Begins) ? SearchMatch.Prefix
            : SearchMatch.Contains;
        return (new SearchHit(record, match), fields.Any(phrase.IsIn));
    }
}
