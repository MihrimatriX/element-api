using System.Text.Json.Nodes;

namespace Element.Science.Catalog;

/// <summary>
/// Read-only, versioned scientific records and the rules for finding them. Knows nothing about HTTP:
/// Http/CatalogRequest.cs turns a query string into a <see cref="RecordQuery"/>, Http/CatalogResponses.cs writes the answer.
/// </summary>
public sealed class ScientificCatalog
{
    private const int MaxNamedUnknownIds = 10;

    private readonly JsonObject[] _records;
    private readonly string[] _searchText; // folded once (same index as _records): the snapshot is immutable, q requests are anonymous

    /// <summary>
    /// A catalog of the given records. A compound catalog needs <paramref name="elementCatalog"/> to understand the elements a caller names.
    /// </summary>
    public ScientificCatalog(IEnumerable<JsonObject> records, CatalogKind kind, ScientificCatalog? elementCatalog = null)
    {
        Kind = kind;
        ElementCatalog = kind == CatalogKind.Elements ? this : elementCatalog;
        _records = records.ToArray();
        if (_records.Length == 0)
            throw new InvalidDataException("Scientific snapshot is empty.");

        foreach (var record in _records)
            Materialize(record);

        _searchText = _records.Select(SearchText.Of).ToArray();
        // Count, not Any: reading every value here makes a non-number in the snapshot stop the host instead of a later request.
        Properties = kind.Properties
            .Where(property => _records.Count(record => property.Value(record) != null) > 0)
            .ToArray();
    }

    /// <summary>The rules this catalog follows.</summary>
    public CatalogKind Kind { get; }

    /// <summary>The elements a caller can name in a filter; null only for a compound catalog that was built without them.</summary>
    public ScientificCatalog? ElementCatalog { get; }

    /// <summary>Every record in snapshot order. Shared by all requests: read them, never change them.</summary>
    public IReadOnlyList<JsonObject> Records => _records;

    /// <summary>The numbers this catalog can sort, range and rank by. Properties without a single value in the snapshot are left out.</summary>
    public IReadOnlyList<NumericProperty> Properties { get; }

    /// <summary>The property keys, for messages that tell a caller what to use.</summary>
    public string PropertyKeys => string.Join(", ", Properties.Select(property => property.Key));

    /// <summary>Elements: id, symbol or atomic number. Compounds: id, slug or PubChem CID. Case-insensitive; null when unknown.</summary>
    public JsonObject? Find(string identifier) => _records.FirstOrDefault(record =>
        EqualsIgnoreCase(record["id"], identifier)
        || EqualsIgnoreCase(record[Kind.NaturalKey], identifier)
        || EqualsIgnoreCase(RecordPath.At(record, Kind.NumericKeyPath), identifier));

    /// <summary>The records a caller lists in <paramref name="parameter"/>, in that order and without duplicates. All of them must exist.</summary>
    public IReadOnlyList<JsonObject> FindAll(IReadOnlyList<string> identifiers, string parameter)
    {
        var found = identifiers.Select(Find).ToArray();
        var unknown = identifiers.Where((_, index) => found[index] == null).Take(MaxNamedUnknownIds).ToArray();
        if (unknown.Length > 0)
            throw new InvalidQueryException($"{parameter} has unknown values: {string.Join(", ", unknown)}. Use {Kind.IdentifierHint}.");

        return found.OfType<JsonObject>().Distinct().ToArray();
    }

    /// <summary>The property with this key, or null.</summary>
    public NumericProperty? FindProperty(string key) =>
        Properties.FirstOrDefault(property => property.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    /// <summary>Records whose names, symbol, formula or identifiers hold every word of the phrase, ignoring case and accents.</summary>
    public IEnumerable<JsonObject> Search(SearchPhrase phrase) => _records.Where((_, index) => phrase.Matches(_searchText[index]));

    /// <summary>The records that pass every condition of the query, in the order it asks for.</summary>
    public IReadOnlyList<JsonObject> Select(RecordQuery query)
    {
        var records = query.Phrase == null ? _records : Search(query.Phrase);
        records = records.Where(record => query.Filters.All(filter => filter.Includes(record)));
        if (query.Only != null)
        {
            // The caller's order, not the snapshot's.
            var allowed = records.ToHashSet();
            records = query.Only.Where(allowed.Contains);
        }

        // LINQ sorts are stable, so ordering by a constant keeps the incoming order for ties and for "no sort".
        return query.Sort.Aggregate(records.OrderBy(_ => 0), (sorted, key) => key.Then(sorted)).ToArray();
    }

    /// <summary>
    /// Checks that every dot path leads to an object property. Any record may prove a path:
    /// media.photo.url exists only where there is a photo.
    /// </summary>
    public void RequirePaths(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (!_records.Any(record => RecordPath.Exists(record, path)))
                throw new InvalidQueryException($"Unknown field '{path}'. Use dot paths to object properties; arrays are selected as a whole.");
        }
    }

    // JsonObject and JsonArray build their children on first access and make no thread-safety promise about it.
    // These records are shared by every request, so all of them are built here, before the first reader.
    private static void Materialize(JsonNode? node)
    {
        if (node is JsonObject jsonObject)
        {
            foreach (var property in jsonObject)
                Materialize(property.Value);
        }
        else if (node is JsonArray jsonArray)
        {
            foreach (var item in jsonArray)
                Materialize(item);
        }
    }

    private static bool EqualsIgnoreCase(JsonNode? node, string value) =>
        string.Equals(node?.ToString(), value, StringComparison.OrdinalIgnoreCase);
}
