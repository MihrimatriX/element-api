using System.Diagnostics;
using Element.Science.Catalog;

namespace Element.Science.Http;

/// <summary>Turns the query string of a list, record or random request into the value objects the catalog works with.</summary>
public static class CatalogRequest
{
    private const int MaxPathsLength = 2048;
    private const int MaxPaths = 32;
    private const int MaxPathDepth = 6;
    private const int MaxFilterValues = 118;

    /// <summary>Filters, search and order: q, ids, sort, has, &lt;property&gt;_min/_max and the filters of the catalog's own kind.</summary>
    public static RecordQuery Query(ScientificCatalog catalog, IQueryCollection query)
    {
        var search = query["q"].ToString().Trim();
        var ids = QueryValues.List(query, "ids", PageRequest.MaxSize);
        var populated = Paths(query, "has");
        var sort = QueryValues.List(query, "sort", SortKey.MaxKeys);

        return new RecordQuery
        {
            Phrase = search == "" ? null : new SearchPhrase(search),
            Filters = [.. KindFilters(catalog, query), .. Ranges(catalog, query), new HasDataFilter(catalog, populated)],
            Only = ids.Length == 0 ? null : catalog.FindAll(ids, "ids"),
            Sort = sort.Select(key => SortKey.Parse(catalog, key)).ToArray(),
        };
    }

    /// <summary>The fields to show. fields wins; otherwise view=full shows every section and view=summary the short form plus include.</summary>
    public static Projection Fields(ScientificCatalog catalog, IQueryCollection query, string defaultView)
    {
        var view = QueryValues.OneOf(query, "view", defaultView, defaultView == "full" ? "summary" : "full");
        var include = Paths(query, "include");
        catalog.RequirePaths(include);
        var fields = Paths(query, "fields");
        if (fields.Length > 0)
            return new Projection(catalog, fields);

        return view == "full" ? Projection.Full(catalog) : Projection.Summary(catalog, include);
    }

    /// <summary>page and pageSize.</summary>
    public static PageRequest Page(IQueryCollection query) => new(
        QueryValues.PositiveInt(query, "page", 1, int.MaxValue),
        QueryValues.PositiveInt(query, "pageSize", PageRequest.DefaultSize, PageRequest.MaxSize));

    private static IEnumerable<RecordFilter> KindFilters(ScientificCatalog catalog, IQueryCollection query)
    {
        bool IsGiven(string name) => query[name].ToString() != "";

        var otherKind = catalog.Kind == CatalogKind.Elements ? CatalogKind.Compounds : CatalogKind.Elements;
        if (otherKind.Filters.FirstOrDefault(IsGiven) is { } foreign)
            throw new InvalidQueryException($"{foreign} applies to {otherKind.Name} only.");

        return catalog.Kind.Filters.Where(IsGiven).Select(name => name switch
        {
            "contains" => new ContainsFilter(Symbols(catalog, query, name)),
            "made_of" => new MadeOfFilter(Symbols(catalog, query, name)),
            "hazard" => new HazardFilter(QueryValues.List(query, name, MaxFilterValues)),
            _ when Classification.Dimensions.Contains(name) =>
                (RecordFilter)new ClassificationFilter(name, QueryValues.Items(query[name].ToString())),
            _ => throw new UnreachableException($"The filter {name} is declared in CatalogKind but not read here."),
        });
    }

    // Symbols of the elements a caller names, by any identifier the element route takes.
    private static string[] Symbols(ScientificCatalog catalog, IQueryCollection query, string name)
    {
        var elements = catalog.ElementCatalog ?? throw new InvalidOperationException("This compound catalog was built without the elements.");
        return elements.FindAll(QueryValues.List(query, name, MaxFilterValues), name).Select(element => element["symbol"]!.ToString()).ToArray();
    }

    private static IEnumerable<RecordFilter> Ranges(ScientificCatalog catalog, IQueryCollection query) => query.Keys
        .Where(key => key.EndsWith("_min", StringComparison.OrdinalIgnoreCase) || key.EndsWith("_max", StringComparison.OrdinalIgnoreCase))
        .Select(key => key[..^"_min".Length])
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Select(key => (
            Property: catalog.FindProperty(key)
                ?? throw new InvalidQueryException($"Unknown range '{key}'. Use _min and _max with one of: {catalog.PropertyKeys}."),
            Min: QueryValues.Number(query, key + "_min"),
            Max: QueryValues.Number(query, key + "_max")))
        // Both empty, as a form sends them: not a range at all.
        .Where(range => range.Min != null || range.Max != null)
        .Select(range => new PropertyRange(range.Property, range.Min, range.Max));

    // A comma-separated list of dot paths (include, fields, has) with size limits against abuse.
    private static string[] Paths(IQueryCollection query, string name)
    {
        var value = query[name].ToString();
        if (value.Length > MaxPathsLength)
            throw new InvalidQueryException($"{name} is too long: at most {MaxPathsLength} characters.");

        var paths = QueryValues.Items(value);
        if (paths.Length > MaxPaths || paths.Any(path => path.Length == 0 || path.Split('.').Length > MaxPathDepth))
            throw new InvalidQueryException($"{name} takes 1 to {MaxPaths} nonempty field paths, at most {MaxPathDepth} levels deep.");

        return paths;
    }
}
