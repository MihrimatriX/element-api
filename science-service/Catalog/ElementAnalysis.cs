using System.Text.Json.Nodes;

namespace Element.Science.Catalog;

/// <summary>What surrounds an element in the periodic table. The lists leave the element itself out.</summary>
public sealed record ElementNeighbors(
    MiniElement Element,
    MiniElement? Previous,
    MiniElement? Next,
    MiniElement? Above,
    MiniElement? Below,
    IEnumerable<MiniElement> SameGroup,
    IEnumerable<MiniElement> SamePeriod);

/// <summary>Elements side by side, one row per property.</summary>
public sealed record ElementComparison(IEnumerable<MiniElement> Elements, IEnumerable<ComparedProperty> Properties);

/// <summary>One property of the compared elements. Highest and lowest are symbols; null on a tie or with fewer than two values.</summary>
public sealed record ComparedProperty(
    string Key, LocalName? Name, string? Unit, IEnumerable<ElementValue> Values, string? Highest, string? Lowest);

/// <summary>An element's number for a property, as the snapshot spells it; null when it has none.</summary>
public sealed record ElementValue(string Symbol, JsonNode? Value);

/// <summary>Answers that need more than one element record.</summary>
public static class ElementAnalysis
{
    /// <summary>Neighbours by atomic number, group and period.</summary>
    public static ElementNeighbors Neighbors(IReadOnlyList<JsonObject> elements, JsonObject element)
    {
        var self = MiniElement.Of(element);
        var group = Position(element, "group");
        var period = Position(element, "period");

        MiniElement? Only(Func<JsonObject, bool> isMatch) => elements.Where(isMatch).Select(MiniElement.Of).FirstOrDefault();
        MiniElement? InGroup(int? targetPeriod) => group == null
            ? null
            : Only(other => Position(other, "group") == group && Position(other, "period") == targetPeriod);
        IEnumerable<MiniElement> Others(string dimension, int? position) => elements
            .Where(other => position != null && other != element && Position(other, dimension) == position)
            .Select(MiniElement.Of);

        return new ElementNeighbors(
            self,
            Only(other => MiniElement.Of(other).AtomicNumber == self.AtomicNumber - 1),
            Only(other => MiniElement.Of(other).AtomicNumber == self.AtomicNumber + 1),
            InGroup(period - 1),
            InGroup(period + 1),
            Others("group", group),
            Others("period", period));
    }

    /// <summary>The given properties of the given elements, both in the given order.</summary>
    public static ElementComparison Compare(IReadOnlyList<JsonObject> elements, IEnumerable<NumericProperty> properties) => new(
        elements.Select(MiniElement.Of),
        properties.Select(property => new ComparedProperty(
            property.Key,
            property.Name,
            property.Unit,
            elements.Select(element => new ElementValue(element["symbol"]!.ToString(), property.Node(element))),
            Extreme(elements, property, values => values.Max()),
            Extreme(elements, property, values => values.Min()))));

    private static string? Extreme(IReadOnlyList<JsonObject> elements, NumericProperty property, Func<IEnumerable<double?>, double?> pick)
    {
        var measured = elements.Where(element => property.Value(element) != null).ToArray();
        if (measured.Length < 2)
            return null;

        var extreme = pick(measured.Select(property.Value));
        var holders = measured.Where(element => property.Value(element) == extreme).ToArray();
        return holders.Length == 1 ? holders[0]["symbol"]!.ToString() : null;
    }

    private static int? Position(JsonObject element, string dimension) => element["classification"]?[dimension]?.GetValue<int>();
}
