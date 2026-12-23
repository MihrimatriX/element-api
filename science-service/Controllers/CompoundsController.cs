using Element.Science.Http;
using Microsoft.AspNetCore.Mvc;

namespace Element.Science.Controllers;

/// <summary>
/// Read-only scientific compound records (v2) served straight from scientific-compounds.json,
/// with sourced measurements and no simulated prices.
/// </summary>
[ApiController]
[Route("api/v2/compounds")]
public sealed class CompoundsController(ScienceData data) : ControllerBase
{
    /// <summary>
    /// Public scientific compounds (excludes preparations/allotropes). Supports q, ids, contains, made_of, hazard, has,
    /// &lt;property&gt;_min/_max, sort, view=summary|full, include, fields, format=json|csv, page and pageSize (1–250).
    /// </summary>
    [HttpGet, HttpHead, AnswersCsv]
    public IActionResult List() => data.Compounds.List(Request);

    /// <summary>One random compound out of those that match the list filters.</summary>
    [HttpGet("random"), HttpHead("random")]
    public IActionResult Random() => data.Compounds.Random(Request);

    /// <summary>Full compound by slug or PubChem CID, with sourced measurements and safety reports.</summary>
    [HttpGet("{identifier}"), HttpHead("{identifier}")]
    public IActionResult Get(string identifier) => data.Compounds.Read(Request, identifier);
}
