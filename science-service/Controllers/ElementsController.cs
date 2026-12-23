using Element.Science.Catalog;
using Element.Science.Http;
using Microsoft.AspNetCore.Mvc;

namespace Element.Science.Controllers;

/// <summary>
/// Read-only scientific element records (v2) served straight from scientific-elements.json.
/// No prices or stock here; unknown values stay null instead of being invented.
/// </summary>
[ApiController]
[Route("api/v2/elements")]
public sealed class ElementsController(ScienceData data) : ControllerBase
{
    private const int MinCompared = 2;
    private const int MaxCompared = 10;

    /// <summary>
    /// Public scientific element catalogue. Supports q, ids, category, block, group, period, state, has, &lt;property&gt;_min/_max,
    /// sort, view=summary|full, include=section, fields=dot.paths, format=json|csv, page and pageSize (1–250).
    /// </summary>
    [HttpGet, HttpHead, AnswersCsv]
    public IActionResult List() => data.Elements.List(Request);

    /// <summary>One random element out of those that match the list filters.</summary>
    [HttpGet("random"), HttpHead("random")]
    public IActionResult Random() => data.Elements.Random(Request);

    /// <summary>2 to 10 elements side by side: ids=fe,cu and optionally properties=density,melting_point (default: all of them).</summary>
    [HttpGet("compare"), HttpHead("compare")]
    public IActionResult Compare() => ApiResult.Answer(Request, () =>
    {
        var elements = data.Elements.FindAll(QueryValues.List(Request.Query, "ids", MaxCompared), "ids");
        if (elements.Count < MinCompared)
            throw new InvalidQueryException($"ids needs {MinCompared} to {MaxCompared} different elements, for example ids=fe,cu.");

        var keys = QueryValues.List(Request.Query, "properties", data.Elements.Properties.Count);
        var properties = keys.Select(key => data.Elements.FindProperty(key)
            ?? throw new InvalidQueryException($"Unknown property '{key}'. Use: {data.Elements.PropertyKeys}.")).Distinct().ToArray();
        return ApiResult.Json(ElementAnalysis.Compare(elements, properties.Length == 0 ? data.Elements.Properties : properties));
    });

    /// <summary>Full scientific record by symbol, atomic number or stable id. Supports view, include and fields.</summary>
    [HttpGet("{identifier}"), HttpHead("{identifier}")]
    public IActionResult Get(string identifier) => data.Elements.Read(Request, identifier);

    /// <summary>The compounds that contain this element, with every parameter of the compound list.</summary>
    [HttpGet("{identifier}/compounds"), HttpHead("{identifier}/compounds"), AnswersCsv]
    public IActionResult Compounds(string identifier) => data.Elements.Find(identifier) is { } element
        ? data.Compounds.List(Request, always: new ContainsFilter(element["symbol"]!.ToString()))
        : data.Elements.NotFound(Request, identifier);

    /// <summary>The elements around this one: by atomic number, in its group and in its period.</summary>
    [HttpGet("{identifier}/neighbors"), HttpHead("{identifier}/neighbors")]
    public IActionResult Neighbors(string identifier) => data.Elements.Find(identifier) is { } element
        ? ApiResult.Json(ElementAnalysis.Neighbors(data.Elements.Records, element))
        : data.Elements.NotFound(Request, identifier);
}
