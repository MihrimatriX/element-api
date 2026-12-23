using System.Buffers;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Element.Science.Catalog;

/// <summary>What a property key means, how many elements have a value and where the ends are.</summary>
public sealed record PropertySummary(
    string Key, LocalName? Name, string Path, string? Unit, int Available, int Missing, ElementValue Min, ElementValue Max);

/// <summary>One property across all elements.</summary>
public sealed record PropertyReport(
    string Key,
    LocalName? Name,
    string? Unit,
    string Path,
    PropertyStatistics Statistics,
    IReadOnlyList<RankedValue> Values,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<GroupStatistics>? Groups)
{
    /// <summary>The line this property has in the list of properties.</summary>
    public static PropertySummary Summarize(IReadOnlyList<JsonObject> elements, NumericProperty property)
    {
        // Stable sort: on a tie the lower atomic number names the end.
        var measured = elements.Where(element => property.Value(element) != null).OrderBy(property.Value).ToArray();
        ElementValue ValueOf(JsonObject element) => new(element["symbol"]!.ToString(), property.Node(element));

        return new PropertySummary(
            property.Key,
            property.Name,
            property.Path,
            property.Unit,
            measured.Length,
            elements.Count - measured.Length,
            ValueOf(measured[0]),
            ValueOf(measured.First(element => property.Value(element) == property.Value(measured[^1]))));
    }

    /// <summary>Writes the values as a table; with <paramref name="groupBy"/> each element's value in that dimension is the last column.</summary>
    public void WriteCsv(IBufferWriter<byte> target, IReadOnlyList<JsonObject> elements, string? groupBy)
    {
        string[] header = ["atomic_number", "symbol", "value", "rank"];
        var rows = Values.Zip(elements, (value, element) =>
        {
            JsonNode?[] row = [value.AtomicNumber, value.Symbol, value.Value, value.Rank];
            return groupBy == null ? row : [.. row, Classification.Of(element, groupBy)];
        });
        Csv.Write(target, groupBy == null ? header : [.. header, groupBy], rows);
    }

    /// <summary>Statistics, every element with its rank, and per-group statistics when <paramref name="groupBy"/> names a classification dimension.</summary>
    public static PropertyReport Of(IReadOnlyList<JsonObject> elements, NumericProperty property, string? groupBy)
    {
        var values = elements.Select(property.Value).ToArray();
        return new PropertyReport(
            property.Key,
            property.Name,
            property.Unit,
            property.Path,
            PropertyStatistics.Of(values),
            elements.Select((element, index) => new RankedValue(
                element["atomic_number"]!.GetValue<int>(),
                element["symbol"]!.ToString(),
                property.Node(element),
                values[index] is { } value ? 1 + values.Count(other => other > value) : null)).ToArray(),
            groupBy == null
                ? null
                : Classification.Groups(elements, groupBy).Select(group => GroupStatistics.Of(group, property)).ToArray());
    }
}

/// <summary>An element's place for a property: rank 1 is the highest value, equal values share a rank, no value has no rank.</summary>
public sealed record RankedValue(int AtomicNumber, string Symbol, JsonNode? Value, int? Rank);

/// <summary>Statistics of the elements in one group; count is how many of them have a value.</summary>
public sealed record GroupStatistics(object Value, int Count, double? Mean, double? Median, double? Min, double? Max)
{
    /// <summary>Statistics of one property inside one group.</summary>
    public static GroupStatistics Of(ElementGroup group, NumericProperty property)
    {
        var statistics = PropertyStatistics.Of(group.Members.Select(property.Value));
        return new GroupStatistics(group.Value, statistics.Count, statistics.Mean, statistics.Median, statistics.Min, statistics.Max);
    }
}

/// <summary>Plain (unweighted) statistics of the values that exist; everything but the counts is null when there is none.</summary>
public sealed record PropertyStatistics(
    int Count, int Missing, double? Min, double? Max, double? Mean, double? Median, double? StandardDeviation)
{
    /// <summary>Statistics of a list where null means "no value". The standard deviation is that of a population: these are all the elements, not a sample.</summary>
    public static PropertyStatistics Of(IEnumerable<double?> values)
    {
        var all = values.ToArray();
        var sorted = all.OfType<double>().Order().ToArray();
        if (sorted.Length == 0)
            return new PropertyStatistics(0, all.Length, null, null, null, null, null);

        var mean = sorted.Average();
        var middle = sorted.Length / 2;
        var median = sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
        var variance = sorted.Average(value => (value - mean) * (value - mean));

        return new PropertyStatistics(
            sorted.Length, all.Length - sorted.Length, sorted[0], sorted[^1],
            SignificantDigits.Round(mean), SignificantDigits.Round(median), SignificantDigits.Round(Math.Sqrt(variance)));
    }
}
