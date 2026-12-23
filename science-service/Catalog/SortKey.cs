using System.Globalization;
using System.Text.Json.Nodes;

namespace Element.Science.Catalog;

/// <summary>One key of a sort order. Records without the value go last in both directions.</summary>
public sealed class SortKey
{
    /// <summary>Most keys one query may combine.</summary>
    public const int MaxKeys = 3;

    // Explicit culture: ç, ğ, ı, ö, ş and ü sort as in Turkish on every host.
    private static readonly StringComparer TurkishOrder = StringComparer.Create(CultureInfo.GetCultureInfo("tr-TR"), ignoreCase: true);

    private readonly Func<IOrderedEnumerable<JsonObject>, IOrderedEnumerable<JsonObject>> _then;

    private SortKey(Func<IOrderedEnumerable<JsonObject>, IOrderedEnumerable<JsonObject>> then) => _then = then;

    /// <summary>Reads "density" or "-density" (descending). Knows name, name_en, the short key of the catalog and its properties.</summary>
    public static SortKey Parse(ScientificCatalog catalog, string text)
    {
        var descending = text.StartsWith('-');
        var key = (descending ? text[1..] : text).ToLowerInvariant();

        if (catalog.FindProperty(key) is { } property)
            return By(property.Value, Comparer<double?>.Default, descending);
        if (key == "name")
            return ByText("names.tr", TurkishOrder, descending);
        if (key == "name_en")
            return ByText("names.en", StringComparer.OrdinalIgnoreCase, descending);
        if (key == catalog.Kind.NaturalKey)
            return ByText(key, StringComparer.OrdinalIgnoreCase, descending);

        throw new InvalidQueryException(
            $"Unknown sort key '{key}'. Use up to {MaxKeys} of: name, name_en, {catalog.Kind.NaturalKey}, {catalog.PropertyKeys}. Put - in front for descending.");
    }

    /// <summary>Orders records that the keys before this one left equal.</summary>
    public IOrderedEnumerable<JsonObject> Then(IOrderedEnumerable<JsonObject> records) => _then(records);

    private static SortKey ByText(string path, IComparer<string?> comparer, bool descending) =>
        By(record => RecordPath.At(record, path)?.ToString(), comparer, descending);

    private static SortKey By<T>(Func<JsonObject, T> read, IComparer<T> comparer, bool descending) => new(records =>
    {
        var missingLast = records.ThenBy(record => read(record) is null);
        return descending ? missingLast.ThenByDescending(read, comparer) : missingLast.ThenBy(read, comparer);
    });
}
