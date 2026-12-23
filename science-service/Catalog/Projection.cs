using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Element.Science.Catalog;

/// <summary>The fields an answer shows: dot paths that exist in the catalog, in the order the caller gave.</summary>
public sealed class Projection
{
    private readonly ScientificCatalog _catalog;
    private readonly string[] _paths;
    private readonly Branch _root = new();

    /// <summary>Shows exactly these paths; every one must exist.</summary>
    public Projection(ScientificCatalog catalog, IEnumerable<string> paths)
    {
        _catalog = catalog;
        _paths = paths.Distinct().ToArray();
        catalog.RequirePaths(_paths);

        // Shallow paths first: "names" already shows what "names.tr" asks for.
        foreach (var path in _paths.OrderBy(path => path.Count(character => character == '.')))
            _root.Add(path.Split('.'));
    }

    /// <summary>Every top-level section.</summary>
    public static Projection Full(ScientificCatalog catalog) => new(catalog, catalog.Records[0].Select(section => section.Key));

    /// <summary>The short form of a record plus the sections a caller asks for.</summary>
    public static Projection Summary(ScientificCatalog catalog, IEnumerable<string> include) => new(catalog, catalog.Kind.SummaryPaths.Concat(include));

    /// <summary>
    /// Writes these fields of <paramref name="record"/> as one JSON object, keeping the nesting (missing values become null).
    /// Straight from the shared record: a copy of every row of a full list costs ten times the size of the answer.
    /// </summary>
    public void Write(Utf8JsonWriter writer, JsonObject record) => _root.Write(writer, record);

    /// <summary>Writes the same fields as a table. Columns come from the whole catalogue, so they do not depend on which rows are shown.</summary>
    public void WriteCsv(IBufferWriter<byte> target, IEnumerable<JsonObject> records)
    {
        var columns = _paths.SelectMany(path => Csv.Columns(_catalog.Records, path)).Distinct().ToArray();
        Csv.Write(target, columns, records.Select(record => columns.Select(column => RecordPath.At(record, column))));
    }

    // One level of the paths: which properties to show, each as a whole (no children) or in part.
    private sealed class Branch
    {
        private readonly OrderedDictionary<string, Branch> _children = [];

        public void Add(ReadOnlySpan<string> path)
        {
            var isNew = !_children.TryGetValue(path[0], out var child);
            if (isNew)
                _children.Add(path[0], child = new Branch());
            // An existing child without children is shown as a whole and already has the deeper path in it.
            if (path.Length > 1 && (isNew || child!._children.Count > 0))
                child!.Add(path[1..]);
        }

        public void Write(Utf8JsonWriter writer, JsonNode? node)
        {
            if (_children.Count == 0)
            {
                if (node == null)
                    writer.WriteNullValue();
                else
                    node.WriteTo(writer, JsonText.Options);
                return;
            }

            writer.WriteStartObject();
            foreach (var (name, child) in _children)
            {
                writer.WritePropertyName(name);
                child.Write(writer, (node as JsonObject)?[name]);
            }

            writer.WriteEndObject();
        }
    }
}
