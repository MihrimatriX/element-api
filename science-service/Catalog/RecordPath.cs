using System.Text.Json.Nodes;

namespace Element.Science.Catalog;

/// <summary>Dot paths into a scientific record ("atomic_properties.radii_pm.van_der_waals") and the rule for what counts as data.</summary>
public static class RecordPath
{
    /// <summary>The value at <paramref name="path"/>; null when it is missing or a parent has no value.</summary>
    public static JsonNode? At(JsonObject record, string path)
    {
        JsonNode? node = record;
        foreach (var part in path.Split('.'))
            node = (node as JsonObject)?[part];

        return node;
    }

    /// <summary>True when every segment of the dot path is an object property (arrays cannot be entered).</summary>
    public static bool Exists(JsonObject record, string path)
    {
        JsonNode? node = record;
        foreach (var part in path.Split('.'))
        {
            if (node is not JsonObject currentObject || !currentObject.TryGetPropertyValue(part, out node))
                return false;
        }

        return true;
    }

    /// <summary>A value counts as data when it holds at least one non-empty scalar somewhere inside it.</summary>
    public static bool HasData(JsonNode? node) => node switch
    {
        null => false,
        JsonObject jsonObject => jsonObject.Any(property => HasData(property.Value)),
        JsonArray jsonArray => jsonArray.Any(HasData),
        _ => node.ToString().Length > 0,
    };
}
