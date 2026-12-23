using System.Globalization;
using System.Text.Json.Nodes;

namespace Element.Science.Catalog;

/// <summary>Elements that share one value of a dimension. Value is what the matching list filter takes; name is null for groups and periods.</summary>
public sealed record ElementGroup(object Value, LocalName? Name, JsonObject[] Members);

/// <summary>The five ways the periodic table groups elements. Labels are the ones the web app shows (elementData.ts, lenses.ts).</summary>
public static class Classification
{
    /// <summary>The dimension whose values are normalised here instead of read as they are; see <see cref="Of"/>.</summary>
    public const string State = "state";

    /// <summary>List filters and group_by values.</summary>
    public static readonly string[] Dimensions = ["category", "block", "group", "period", State];

    /// <summary>Values of the state filter: measured states, then "expected" for elements nobody has observed in bulk.</summary>
    public static readonly string[] States = ["solid", "liquid", "gas", Expected];

    private const string Expected = "expected";

    // Table order, left to right. Groups and periods are plain numbers and need no label.
    private static readonly Dictionary<string, (string Value, LocalName Name)[]> Labels = new()
    {
        ["category"] =
        [
            ("alkali", new("Alkali metal", "Alkali metal")),
            ("alkaline", new("Toprak alkali metal", "Alkaline earth metal")),
            ("transition", new("Geçiş metali", "Transition metal")),
            ("post", new("Metal", "Post-transition metal")),
            ("metalloid", new("Yarı metal", "Metalloid")),
            ("nonmetal", new("Ametal", "Nonmetal")),
            ("halogen", new("Halojen", "Halogen")),
            ("noble", new("Soy gaz", "Noble gas")),
            ("lanthanide", new("Lantanit", "Lanthanide")),
            ("actinide", new("Aktinit", "Actinide")),
        ],
        ["block"] =
        [
            ("s", new("s bloğu", "s-block")),
            ("p", new("p bloğu", "p-block")),
            ("d", new("d bloğu", "d-block")),
            ("f", new("f bloğu", "f-block")),
        ],
        [State] =
        [
            ("solid", new("Katı", "Solid")),
            ("liquid", new("Sıvı", "Liquid")),
            ("gas", new("Gaz", "Gas")),
            (Expected, new("Beklenen (ölçülmemiş)", "Expected (not measured)")),
        ],
    };

    /// <summary>The element's value in a dimension, as the list filter spells it; null when it has none (f-block elements have no group).</summary>
    public static string? Of(JsonObject element, string dimension)
    {
        if (dimension != State)
            return element["classification"]?[dimension]?.ToString();

        // The source words predicted states as "expected to be a solid"; those must not count as measured solids.
        var state = element["thermodynamic_properties"]?["standard_state"]?.ToString();
        return state?.StartsWith(Expected, StringComparison.Ordinal) == true ? Expected : state;
    }

    /// <summary>Every value of a dimension with its elements, in table order. Elements without a value are in no group.</summary>
    public static IEnumerable<ElementGroup> Groups(IReadOnlyList<JsonObject> elements, string dimension)
    {
        var members = elements.ToLookup(element => Of(element, dimension));
        if (Labels.TryGetValue(dimension, out var labels))
            return labels.Select(label => new ElementGroup(label.Value, label.Name, members[label.Value].ToArray()));

        return members
            .Where(group => group.Key != null)
            .Select(group => new ElementGroup(int.Parse(group.Key!, CultureInfo.InvariantCulture), null, group.ToArray()))
            .OrderBy(group => (int)group.Value);
    }
}
