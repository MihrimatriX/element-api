using System.Buffers;
using System.Text;
using System.Text.Json.Nodes;

namespace Element.Science.Catalog;

/// <summary>RFC 4180 text in UTF-8: comma, CRLF, a header row, quotes only where they are needed.</summary>
public static class Csv
{
    /// <summary>Writes one header row, then one row per record. A missing value is an empty cell.</summary>
    public static void Write(IBufferWriter<byte> target, IEnumerable<string> header, IEnumerable<IEnumerable<JsonNode?>> rows)
    {
        WriteLine(target, header);
        foreach (var row in rows)
            WriteLine(target, row.Select(Cell));
    }

    /// <summary>
    /// The leaf paths under <paramref name="path"/>: an object becomes one column per key, everything else is one column.
    /// Looks at every record, because a value can be null in one and an object in the next.
    /// </summary>
    public static IEnumerable<string> Columns(IReadOnlyList<JsonObject> records, string path)
    {
        var keys = records
            .Select(record => RecordPath.At(record, path))
            .OfType<JsonObject>()
            .SelectMany(value => value.Select(property => property.Key))
            .Distinct()
            .ToArray();

        return keys.Length == 0 ? [path] : keys.SelectMany(key => Columns(records, path + "." + key));
    }

    private static void WriteLine(IBufferWriter<byte> target, IEnumerable<string> cells) =>
        Encoding.UTF8.GetBytes(string.Join(',', cells.Select(Escape)) + "\r\n", target);

    // Scalars as they are, lists of scalars joined with ";", lists of objects as JSON text.
    private static string Cell(JsonNode? node) => node switch
    {
        null => "",
        JsonArray list when list.All(item => item is null or JsonValue) => string.Join(';', list.Select(item => item?.ToString())),
        JsonValue => node.ToString(),
        _ => node.ToJsonString(JsonText.Options),
    };

    private static string Escape(string cell) =>
        cell.AsSpan().ContainsAny("\",\r\n") ? "\"" + cell.Replace("\"", "\"\"") + "\"" : cell;
}
