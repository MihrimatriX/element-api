using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Element.Science.Catalog;

namespace Element.Science.Http;

/// <summary>One result of /search. An element has a symbol; a compound has a slug and a formula.</summary>
public sealed record SearchResult(
    string Type,
    string Id,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Symbol,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Slug,
    LocalName Names,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Formula,
    string Match,
    string Href)
{
    /// <summary>The hit as /search shows it.</summary>
    public static SearchResult Of(SearchHit hit)
    {
        var symbol = hit.Record["symbol"]?.ToString();
        var slug = hit.Record["slug"]?.ToString();
        return new SearchResult(
            symbol != null ? "element" : "compound",
            hit.Record["id"]!.ToString(),
            symbol,
            slug,
            MiniElement.NamesOf(hit.Record),
            hit.Record["display_formula"]?.ToString(),
            hit.Match.ToString().ToLowerInvariant(),
            symbol != null ? Links.Element(symbol) : Links.Compound(slug!));
    }
}

/// <summary>One line of /classifications; href is the element list with the matching filter. Groups and periods have no name.</summary>
public sealed record ClassificationEntry(
    object Value,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LocalName? Name,
    int Count,
    IEnumerable<string> Symbols,
    string Href)
{
    /// <summary>The group as /classifications shows it.</summary>
    public static ClassificationEntry Of(string dimension, ElementGroup group) => new(
        group.Value,
        group.Name,
        group.Members.Length,
        group.Members.Select(element => element["symbol"]!.ToString()),
        Links.ElementsWith(dimension, group.Value));
}

/// <summary>A compound that /tools/molar-mass recognises.</summary>
public sealed record KnownCompound(string Slug, LocalName Names, string Href)
{
    /// <summary>The compound record as the tool shows it.</summary>
    public static KnownCompound Of(JsonObject compound)
    {
        var slug = compound["slug"]!.ToString();
        return new KnownCompound(slug, MiniElement.NamesOf(compound), Links.Compound(slug));
    }
}
