using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Element.Science.Catalog;

/// <summary>What a caller searches for: 1 to 120 characters, one or more words, compared in folded form.</summary>
public sealed class SearchPhrase
{
    /// <summary>Most characters a phrase may have.</summary>
    public const int MaxLength = 120;

    private readonly string[] _words;
    private readonly string _folded;

    /// <summary>Trims the text and refuses an empty, a very long and an undecodable one.</summary>
    public SearchPhrase(string text)
    {
        Text = text.Trim();
        if (Text.Length is 0 or > MaxLength)
            throw new InvalidQueryException($"q must be 1 to {MaxLength} characters of a name, symbol, formula or number.");

        try
        {
            // Folded first: decomposing a character can produce a blank ("¨" is a blank and an accent).
            _words = SearchText.Fold(Text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        }
        catch (ArgumentException)
        {
            // What string.Normalize makes of U+FFFE and of half a surrogate pair.
            throw new InvalidQueryException("q contains a character that is not valid Unicode text.");
        }

        _folded = string.Join(' ', _words);
    }

    /// <summary>The text as the caller wrote it, without the blanks around it.</summary>
    public string Text { get; }

    /// <summary>
    /// True when every word is somewhere in the folded text of a record (<see cref="SearchText.Of"/>). The fields in it are
    /// separated and a word has no blank, so a match never runs from one field into the next. A phrase of nothing but accents matches nothing.
    /// </summary>
    public bool Matches(string folded) => _words.Length > 0 && _words.All(word => folded.Contains(word, StringComparison.Ordinal));

    /// <summary>True when the folded text contains the whole phrase.</summary>
    public bool IsIn(string folded) => _folded.Length > 0 && folded.Contains(_folded, StringComparison.Ordinal);

    /// <summary>True when the folded text is this phrase.</summary>
    public bool Is(string folded) => folded == _folded;

    /// <summary>True when the folded text begins with this phrase.</summary>
    public bool Begins(string folded) => folded.StartsWith(_folded, StringComparison.Ordinal);

    /// <summary>True when any word of the folded text begins with this phrase.</summary>
    public bool BeginsAWordOf(string folded)
    {
        for (var at = folded.IndexOf(_folded, StringComparison.Ordinal); at >= 0; at = folded.IndexOf(_folded, at + 1, StringComparison.Ordinal))
        {
            if (at == 0 || !char.IsLetterOrDigit(folded[at - 1]))
                return true;
        }

        return false;
    }
}

/// <summary>Accent-free, case-free text for q and /search: "bakır", "bakir" and "BAKIR" all compare equal.</summary>
public static class SearchText
{
    /// <summary>
    /// Lower-cases and strips accents.
    /// Turkish İ goes first: invariant lower-casing leaves U+0130 alone, and stripping its dot would then
    /// leave a capital I, so "iyot" never matched "İyot".
    /// </summary>
    public static string Fold(string value)
    {
        var decomposed = value
            .Replace('İ', 'i')
            .ToLowerInvariant()
            .Replace('ı', 'i')
            // Compatibility decomposition also maps formula subscripts (H₂O) to digits.
            .Normalize(NormalizationForm.FormKD);

        return string.Concat(decomposed.Where(character =>
            CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark));
    }

    /// <summary>Names in every language. Only the values: serializing the object indexed "tr", "en" and "null" on almost every row.</summary>
    public static IEnumerable<string> Names(JsonObject record) =>
        (record["names"] as JsonObject)?.Select(pair => pair.Value?.GetValue<string>()).OfType<string>() ?? [];

    /// <summary>Display formula and Hill formula of a compound; nothing for an element.</summary>
    public static IEnumerable<string> Formulas(JsonObject record) => Texts(record["display_formula"], RecordPath.At(record, "molecular_properties.molecular_formula"));

    /// <summary>Everything that names exactly this record: id, symbol or slug, atomic number or PubChem CID.</summary>
    public static IEnumerable<string> Identifiers(JsonObject record) => Texts(
        record["id"], record["symbol"], record["slug"], record["atomic_number"], RecordPath.At(record, "identifiers.pubchem_cid"));

    /// <summary>The folded text that q searches.</summary>
    public static string Of(JsonObject record) =>
        Fold(string.Join(' ', Identifiers(record).Concat(Names(record)).Concat(Formulas(record))));

    private static IEnumerable<string> Texts(params JsonNode?[] nodes) => nodes.OfType<JsonNode>().Select(node => node.ToString());
}
