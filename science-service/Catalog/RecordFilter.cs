using System.Text.Json.Nodes;

namespace Element.Science.Catalog;

/// <summary>One condition of a query. The closed set of conditions is the subclasses in this file; a query combines them with AND.</summary>
public abstract class RecordFilter
{
    /// <summary>True when the record meets the condition.</summary>
    public abstract bool Includes(JsonObject record);
}

/// <summary>Elements whose category, block, group, period or state is one of the accepted values.</summary>
public sealed class ClassificationFilter : RecordFilter
{
    private readonly string _dimension;
    private readonly HashSet<string> _accepted;

    /// <summary>An unknown category or group matches nothing, as it always has; state is newer and refuses values it does not know.</summary>
    public ClassificationFilter(string dimension, IEnumerable<string> accepted)
    {
        _dimension = dimension;
        _accepted = accepted.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (dimension == Classification.State && !_accepted.IsSubsetOf(Classification.States))
            throw new InvalidQueryException($"state must be one of: {string.Join(", ", Classification.States)}.");
    }

    /// <inheritdoc />
    public override bool Includes(JsonObject record) => Classification.Of(record, _dimension) is { } own && _accepted.Contains(own);
}

/// <summary>Compounds that have all of these elements.</summary>
public sealed class ContainsFilter(params IReadOnlyList<string> symbols) : RecordFilter
{
    /// <inheritdoc />
    public override bool Includes(JsonObject record) => symbols.All(Composition.SymbolsOf(record).Contains);
}

/// <summary>Compounds that have no element outside this set.</summary>
public sealed class MadeOfFilter(IReadOnlyList<string> symbols) : RecordFilter
{
    /// <inheritdoc />
    public override bool Includes(JsonObject record) => Composition.SymbolsOf(record).All(symbols.Contains);
}

/// <summary>Compounds reported with at least one of these GHS hazard codes.</summary>
public sealed class HazardFilter(IReadOnlyList<string> codes) : RecordFilter
{
    /// <inheritdoc />
    public override bool Includes(JsonObject record) => (RecordPath.At(record, "safety.ghs.hazard_codes") as JsonArray ?? [])
        .Any(code => codes.Contains(code?.ToString(), StringComparer.OrdinalIgnoreCase));
}

/// <summary>Records that hold data at every one of these paths.</summary>
public sealed class HasDataFilter : RecordFilter
{
    private readonly IReadOnlyList<string> _paths;

    /// <summary>Every path must exist in the catalog.</summary>
    public HasDataFilter(ScientificCatalog catalog, IReadOnlyList<string> paths)
    {
        catalog.RequirePaths(paths);
        _paths = paths;
    }

    /// <inheritdoc />
    public override bool Includes(JsonObject record) => _paths.All(path => RecordPath.HasData(RecordPath.At(record, path)));
}

/// <summary>Records whose number lies between two limits, both included. A record without the number is in no range.</summary>
public sealed class PropertyRange : RecordFilter
{
    private readonly NumericProperty _property;
    private readonly double _min;
    private readonly double _max;

    /// <summary>A missing limit leaves that side open.</summary>
    public PropertyRange(NumericProperty property, double? min, double? max)
    {
        if (min is { } low && !double.IsFinite(low) || max is { } high && !double.IsFinite(high))
            throw new InvalidQueryException($"The limits of {property.Key} must be finite numbers.");
        if (min > max)
            throw new InvalidQueryException($"{property.Key}_min must not be greater than {property.Key}_max.");

        _property = property;
        _min = min ?? double.NegativeInfinity;
        _max = max ?? double.PositiveInfinity;
    }

    /// <inheritdoc />
    public override bool Includes(JsonObject record) => _property.Value(record) is { } value && value >= _min && value <= _max;
}

/// <summary>The atoms of a compound.</summary>
public static class Composition
{
    /// <summary>The symbols of the elements in a compound record.</summary>
    public static string[] SymbolsOf(JsonObject compound) =>
        compound["composition"]!.AsArray().Select(part => part!["symbol"]!.GetValue<string>()).ToArray();

    /// <summary>How many atoms of each element are in one formula unit of a compound record.</summary>
    public static IReadOnlyDictionary<string, long> AtomsOf(JsonObject compound) =>
        compound["composition"]!.AsArray().ToDictionary(part => part!["symbol"]!.GetValue<string>(), part => part!["count"]!.GetValue<long>());
}
