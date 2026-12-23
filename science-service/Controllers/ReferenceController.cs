using System.Buffers;
using Element.Science.Catalog;
using Element.Science.Http;
using Microsoft.AspNetCore.Mvc;

namespace Element.Science.Controllers;

/// <summary>What the API offers and what the data says as a whole: index, search, classifications, properties, coverage and the OpenAPI contract.</summary>
[ApiController]
[Route("api/v2")]
public sealed class ReferenceController(ScienceData data) : ControllerBase
{
    private const string Repository = "https://github.com/MihrimatriX/element-api/blob/main/";
    private const int DefaultSearchLimit = 10;
    private const int MaxSearchLimit = 50;

    private static readonly object[] Endpoints =
    [
        Entry("/api/v2/elements", "118 elements: filter, sort, page, choose fields, JSON or CSV."),
        Entry("/api/v2/elements/{identifier}", "One element by symbol, atomic number or id."),
        Entry("/api/v2/elements/{identifier}/compounds", "Compounds that contain the element; takes the compound list parameters."),
        Entry("/api/v2/elements/{identifier}/neighbors", "Previous, next, above, below, same group and same period."),
        Entry("/api/v2/elements/compare", "2 to 10 elements side by side: ids=fe,cu."),
        Entry("/api/v2/elements/random", "One random element; takes the list filters."),
        Entry("/api/v2/compounds", "Compounds: filter by element, hazard code or range, sort, page, JSON or CSV."),
        Entry("/api/v2/compounds/{identifier}", "One compound by slug or PubChem CID."),
        Entry("/api/v2/compounds/random", "One random compound; takes the list filters."),
        Entry("/api/v2/search", "q=demir finds elements and compounds together, best match first."),
        Entry("/api/v2/classifications", "Categories, blocks, groups, periods and states with their elements."),
        Entry("/api/v2/properties", "The numeric element properties and how many elements have each."),
        Entry("/api/v2/properties/{key}", "One property for all elements: statistics, ranks and groups, JSON or CSV."),
        Entry("/api/v2/tools/molar-mass", "formula=H2SO4: molar mass, composition, mass and mole conversion."),
        Entry("/api/v2/tools/balance", "equation=Fe %2B O2 -> Fe2O3: smallest whole-number coefficients."),
        Entry("/api/v2/coverage", "Record counts and the sections that have no data yet."),
        Entry("/api/v2/openapi.json", "OpenAPI contract."),
    ];

    /// <summary>Where to start: every endpoint with one line of description.</summary>
    [HttpGet, HttpHead]
    public IActionResult Index() => ApiResult.Json(new
    {
        Name = "ElementAPI",
        Version = "2.0",
        Data = new { Elements = data.Elements.Records.Count, Compounds = data.Compounds.Records.Count, data.RetrievedAt },
        Documentation = Repository + "docs/kilavuz/science.md",
        Openapi = "/api/v2/openapi.json",
        Terms = Repository + "docs/API-TERMS.md",
        Endpoints,
    });

    /// <summary>Searches both catalogues with q (1–120 characters); limit is 1–50, count is the number of all matches.</summary>
    [HttpGet("search"), HttpHead("search")]
    public IActionResult Search() => ApiResult.Answer(Request, () =>
    {
        var phrase = new SearchPhrase(Request.Query["q"].ToString());
        var limit = QueryValues.PositiveInt(Request.Query, "limit", DefaultSearchLimit, MaxSearchLimit);

        var hits = CatalogSearch.Find(data.Elements, data.Compounds, phrase);
        return ApiResult.Json(new { Query = phrase.Text, Count = hits.Length, Results = hits.Take(limit).Select(SearchResult.Of) });
    });

    /// <summary>Every category, block, group, period and state with its elements and the list filter that returns them.</summary>
    [HttpGet("classifications"), HttpHead("classifications")]
    public IActionResult Classifications() => ApiResult.Json(new
    {
        Categories = Entries("category"),
        Blocks = Entries("block"),
        Groups = Entries("group"),
        Periods = Entries("period"),
        States = Entries("state"),
    });

    /// <summary>The numeric element properties: key, unit, how many elements have a value, lowest and highest.</summary>
    [HttpGet("properties"), HttpHead("properties")]
    public IActionResult Properties() => ApiResult.Json(new
    {
        Info = new { data.Elements.Properties.Count },
        Results = data.Elements.Properties
            .Select(property => PropertyReport.Summarize(data.Elements.Records, property))
            .Select(line => new { line.Key, line.Name, line.Path, line.Unit, line.Available, line.Missing, line.Min, line.Max, Href = Links.Property(line.Key) }),
    });

    /// <summary>One property for all 118 elements. group_by adds statistics per category, block, group, period or state; format=csv returns the values as a table.</summary>
    [HttpGet("properties/{key}"), HttpHead("properties/{key}"), AnswersCsv]
    public IActionResult Property(string key) => ApiResult.Answer(Request, () =>
    {
        if (data.Elements.FindProperty(key) is not { } property)
            return ApiResult.Problem(Request, 404, "Unknown property", $"'{key}' is not a property. Use one of: {data.Elements.PropertyKeys}.");

        var isGrouped = Request.Query["group_by"].ToString() != "";
        var groupBy = isGrouped ? QueryValues.OneOf(Request.Query, "group_by", Classification.Dimensions) : null;
        var elements = data.Elements.Records;
        var report = PropertyReport.Of(elements, property, groupBy);
        return QueryValues.IsCsv(Request.Query)
            ? ApiResult.Csv(Request, property.Key, target => report.WriteCsv(target, elements, groupBy))
            : ApiResult.Json(report);
    });

    /// <summary>Record counts and the element sections without any data. Its keys are older than snake_case here and stay as they are.</summary>
    [HttpGet("coverage"), HttpHead("coverage")]
    public IActionResult Coverage() => ApiResult.Json(new Dictionary<string, object>
    {
        ["schemaVersion"] = "2.0",
        ["elements"] = data.Elements.Records.Count,
        ["compounds"] = data.Compounds.Records.Count,
        ["retrievedAt"] = data.RetrievedAt,
        ["unavailableElementSections"] = data.UnavailableElementSections,
        ["nullMeaning"] = "Not available in this snapshot; not zero.",
    });

    /// <summary>The published OpenAPI contract.</summary>
    [HttpGet("openapi.json"), HttpHead("openapi.json")]
    public IActionResult OpenApi() => new Utf8Answer("application/json; charset=utf-8", target => target.Write(data.OpenApi));

    private static object Entry(string path, string description) => new { path, description };

    private IEnumerable<ClassificationEntry> Entries(string dimension) =>
        Classification.Groups(data.Elements.Records, dimension).Select(group => ClassificationEntry.Of(dimension, group));
}
