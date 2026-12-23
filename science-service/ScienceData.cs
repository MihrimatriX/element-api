using System.Text.Json.Nodes;
using Element.Science.Catalog;
using Element.Science.Chemistry;

namespace Element.Science;

/// <summary>The immutable files behind every v2 endpoint. Registered once and loaded before the host starts.</summary>
public sealed class ScienceData
{
    private const int ExpectedElementCount = 118;

    /// <summary>118 elements, ordered by atomic number.</summary>
    public ScientificCatalog Elements { get; }

    /// <summary>Scientific compound records, in snapshot order.</summary>
    public ScientificCatalog Compounds { get; }

    /// <summary>The same elements as the chemistry tools need them, by symbol.</summary>
    public IReadOnlyDictionary<string, ChemicalElement> ChemicalElements { get; }

    /// <summary>The date the element snapshot was taken.</summary>
    public string RetrievedAt { get; }

    /// <summary>Top-level element sections (taken from the first element) that no element has any data for.</summary>
    public string[] UnavailableElementSections { get; }

    /// <summary>The published OpenAPI contract (web-app/public/openapi.json), byte for byte.</summary>
    public byte[] OpenApi { get; }

    /// <summary>Loads the Data folder next to the program.</summary>
    public ScienceData()
        : this(Path.Combine(AppContext.BaseDirectory, "Data"))
    {
    }

    /// <summary>Loads everything in a folder; a broken or incomplete file must stop the host instead of serving partial data.</summary>
    public ScienceData(string folder)
    {
        JsonObject[] ReadRecords(string filename) =>
            JsonNode.Parse(File.ReadAllBytes(Path.Combine(folder, filename)))!.AsArray().Select(node => node!.AsObject()).ToArray();

        OpenApi = File.ReadAllBytes(Path.Combine(folder, "openapi.json"));
        Elements = new ScientificCatalog(ReadRecords("scientific-elements.json"), CatalogKind.Elements);
        if (Elements.Records.Count != ExpectedElementCount)
            throw new InvalidDataException($"Expected {ExpectedElementCount} elements, found {Elements.Records.Count}.");

        Compounds = new ScientificCatalog(ReadRecords("scientific-compounds.json"), CatalogKind.Compounds, Elements);
        ChemicalElements = Elements.Records.Select(ToChemicalElement).ToDictionary(element => element.Symbol);
        RetrievedAt = Elements.Records[0]["provenance"]!["retrieved_at"]!.ToString();
        UnavailableElementSections = Elements.Records[0]
            .Select(section => section.Key)
            .Where(section => !Elements.Records.Any(record => RecordPath.HasData(record[section])))
            .ToArray();
    }

    private static ChemicalElement ToChemicalElement(JsonObject record)
    {
        var (atomicNumber, symbol, names) = MiniElement.Of(record);
        return new ChemicalElement(atomicNumber, symbol, names, record["atomic_properties"]!["atomic_mass"]!.GetValue<decimal>());
    }
}
