using Element.Services.Element.API.DTOs;
using Element.Services.Element.Core.Application;
using Element.Services.Element.Core.Domain;
using Element.Services.Element.Core.Entities;
using Element.Shared.Http;
using Microsoft.AspNetCore.Mvc;

namespace Element.Services.Element.API.Controllers;

/// <summary>
/// Chemical elements: catalogue listing, filtering, search, comparison, periodic neighbours, price history and
/// ticker. The controller reads the query string and shapes the answer; what is asked of the catalogue is in
/// <see cref="CatalogueQueries"/> and <see cref="MarketQueries"/>.
/// Responses carry live prices (15 s tick): shared caches may keep them 5 s.
/// </summary>
[ApiController]
[Route("api/v1/[controller]")]
[ResponseCache(Duration = 5)]
public class ElementsController : ControllerBase
{
    private const int MaxSearchLength = 120;
    private const int MinCompareSymbols = 2;
    private const int MaxCompareSymbols = 6;
    private const int DefaultRelatedLimit = 6;
    private const int MaxRelatedLimit = 20;
    private const int DefaultHistoryLimit = 20;
    private const int MaxHistoryLimit = 365;

    private readonly CatalogueQueries _catalogue;
    private readonly MarketQueries _market;
    private readonly IConfiguration _configuration;

    public ElementsController(CatalogueQueries catalogue, MarketQueries market, IConfiguration configuration)
    {
        _catalogue = catalogue;
        _market = market;
        _configuration = configuration;
    }

    /// <summary>
    /// Lists chemical elements with optional filtering and sorting. All query
    /// parameters are optional; with none supplied the full catalogue is returned
    /// ordered by atomic number.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(PaginatedResponse<ElementResponseDto>), 200)]
    public async Task<IActionResult> GetAll(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = PageRequest.DefaultSize,
        [FromQuery] string? category = null,
        [FromQuery] string? block = null,
        [FromQuery] string? phase = null,
        [FromQuery] int? group = null,
        [FromQuery] int? period = null,
        [FromQuery] decimal? minPrice = null,
        [FromQuery] decimal? maxPrice = null,
        [FromQuery] bool? inStock = null,
        [FromQuery] string? sort = null,
        [FromQuery] string? order = null,
        CancellationToken ct = default)
    {
        var filter = new ElementFilter
        {
            Category = category,
            Block = block,
            Phase = phase,
            Group = group,
            Period = period,
            MinPrice = minPrice,
            MaxPrice = maxPrice,
            InStockOnly = inStock,
            Sort = ElementFilter.ParseSort(sort),
            Descending = string.Equals(order, "desc", StringComparison.OrdinalIgnoreCase)
        };

        var elements = await _catalogue.ListAsync(filter, ct);
        return Ok(Paginate(elements, new PageRequest(page, pageSize), "/api/v1/elements"));
    }

    /// <summary>Searches elements by name, Turkish name, symbol or atomic number.</summary>
    [HttpGet("search")]
    [ProducesResponseType(typeof(PaginatedResponse<ElementResponseDto>), 200)]
    public async Task<IActionResult> Search(
        [FromQuery] string q,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = PageRequest.DefaultSize,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(q))
        {
            return BadRequestProblem("Search query 'q' is required.");
        }

        if (q.Length > MaxSearchLength)
        {
            return BadRequestProblem("Search query 'q' must not exceed 120 characters.");
        }

        var elements = await _catalogue.ListAsync(new ElementFilter { Search = q }, ct);
        return Ok(Paginate(elements, new PageRequest(page, pageSize), "/api/v1/elements/search"));
    }

    /// <summary>Retrieves a specific element by symbol (e.g. 'Au').</summary>
    [HttpGet("{symbol}")]
    [ProducesResponseType(typeof(ElementResponseDto), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> GetBySymbol(string symbol, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(symbol))
        {
            return BadRequestProblem("Symbol is required.");
        }

        return await _catalogue.FindAsync(symbol, ct) is { } element ? Ok(MapToDto(element)) : ElementNotFound(symbol);
    }

    /// <summary>Returns a random element from the periodic table.</summary>
    [HttpGet("random")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType(typeof(ElementResponseDto), 200)]
    public async Task<IActionResult> GetRandom(CancellationToken ct = default) =>
        await _catalogue.RandomAsync(ct) is { } element
            ? Ok(MapToDto(element))
            : Problem(detail: "No elements found.", statusCode: StatusCodes.Status404NotFound);

    /// <summary>
    /// Compares two or more elements side by side and reports per-metric winners
    /// (cheapest, most expensive, heaviest, lightest, highest melting, densest).
    /// </summary>
    [HttpGet("compare")]
    [ProducesResponseType(typeof(ElementComparisonResponseDto), 200)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> Compare([FromQuery] string symbols, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(symbols))
        {
            return BadRequestProblem("Provide 'symbols' as a comma-separated list, e.g. ?symbols=au,ag,cu.");
        }

        var requestedSymbols = symbols.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (requestedSymbols.Length < MinCompareSymbols)
        {
            return BadRequestProblem("Comparison needs at least two symbols.");
        }

        if (requestedSymbols.Length > MaxCompareSymbols)
        {
            return BadRequestProblem("Comparison supports at most six symbols.");
        }

        // In the caller's order; unknown symbols are dropped.
        var elements = await _catalogue.ManyAsync(requestedSymbols, ct);
        if (elements.Count == 0)
        {
            return Problem(detail: "None of the requested symbols were found.", statusCode: StatusCodes.Status404NotFound);
        }

        return Ok(new ElementComparisonResponseDto
        {
            Elements = elements.Select(MapToDto).ToList(),
            Comparison = ElementAnalytics.Compare(elements)
        });
    }

    /// <summary>Returns the direct periodic-table neighbours of an element.</summary>
    [HttpGet("{symbol}/neighbors")]
    [ProducesResponseType(typeof(IEnumerable<ElementResponseDto>), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> GetNeighbors(string symbol, CancellationToken ct = default) =>
        await _catalogue.NeighborsAsync(symbol, ct) is { } neighbors
            ? Ok(neighbors.Select(MapToDto).ToList())
            : ElementNotFound(symbol);

    /// <summary>Returns same-category elements closest by atomic number.</summary>
    [HttpGet("{symbol}/related")]
    [ProducesResponseType(typeof(IEnumerable<ElementResponseDto>), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> GetRelated(string symbol, [FromQuery] int limit = DefaultRelatedLimit, CancellationToken ct = default) =>
        await _catalogue.RelatedAsync(symbol, limit is < 1 or > MaxRelatedLimit ? DefaultRelatedLimit : limit, ct) is { } related
            ? Ok(related.Select(MapToDto).ToList())
            : ElementNotFound(symbol);

    /// <summary>Retrieves the price history for an element (API key required at the gateway).</summary>
    [HttpGet("{symbol}/history")]
    [ResponseCache(Duration = 5, Location = ResponseCacheLocation.Client)] // key-gated: never from a shared cache
    [ProducesResponseType(typeof(IEnumerable<ElementPriceHistory>), 200)]
    public async Task<IActionResult> GetPriceHistory(string symbol, [FromQuery] int limit = DefaultHistoryLimit, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(symbol))
        {
            return BadRequestProblem("Symbol is required.");
        }

        return Ok(await _catalogue.HistoryAsync(symbol, limit is < 1 or > MaxHistoryLimit ? DefaultHistoryLimit : limit, ct));
    }

    /// <summary>Public ticker: last / bid / ask derived from house spread. No API key at the gateway.</summary>
    [HttpGet("{symbol}/ticker")]
    [ProducesResponseType(typeof(TickerResponseDto), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> GetTicker(string symbol, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(symbol))
        {
            return BadRequestProblem("Symbol is required.");
        }

        return await _market.TickerAsync(symbol, ct) is { } ticker ? Ok(TickerResponseDto.From(ticker)) : ElementNotFound(symbol);
    }

    private string GetBaseUrl() => PublicBaseUrl.Resolve(Request, _configuration);

    private ElementResponseDto MapToDto(ChemicalElement element) => ElementDtoMapper.ToDto(element, GetBaseUrl());

    private ObjectResult BadRequestProblem(string detail) => Problem(detail: detail, statusCode: StatusCodes.Status400BadRequest);

    private ObjectResult ElementNotFound(string symbol) =>
        Problem(detail: $"Chemical element with symbol '{symbol}' was not found.", statusCode: StatusCodes.Status404NotFound);

    /// <summary>
    /// One page with next/prev links. The links echo every other query parameter the caller sent (escaped), so
    /// filters and sort survive paging.
    /// </summary>
    private PaginatedResponse<ElementResponseDto> Paginate(IReadOnlyList<ChemicalElement> source, PageRequest request, string path)
    {
        var linkPrefix = GetBaseUrl() + path;
        // Query keys are case-insensitive, so "Page"/"PAGESIZE" are dropped too before the new values are added.
        var keptParameters = Request.Query
            .Where(parameter => !IsPagingKey(parameter.Key))
            .SelectMany(parameter => parameter.Value.Select(value => KeyValuePair.Create(parameter.Key, value)));
        string PageLink(int targetPage) => linkPrefix + QueryString.Create(keptParameters.Concat(
        [
            KeyValuePair.Create("page", (string?)targetPage.ToString()),
            KeyValuePair.Create("pageSize", (string?)request.PageSize.ToString())
        ]));

        return request.Cut(source, MapToDto, PageLink, minPages: 1);
    }

    private static bool IsPagingKey(string key) =>
        key.Equals("page", StringComparison.OrdinalIgnoreCase) || key.Equals("pageSize", StringComparison.OrdinalIgnoreCase);
}
