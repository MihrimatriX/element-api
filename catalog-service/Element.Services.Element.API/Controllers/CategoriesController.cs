using Element.Services.Element.API.DTOs;
using Element.Services.Element.Core.Application;
using Element.Services.Element.Core.Entities;
using Element.Shared.Http;
using Microsoft.AspNetCore.Mvc;

namespace Element.Services.Element.API.Controllers;

/// <summary>
/// Manages chemical element categories and classification groups.
/// Category rows are migration seed data (change only on deploy); element pages carry live prices.
/// </summary>
[ApiController]
[Route("api/v1/[controller]")]
[ResponseCache(Duration = 300)]
public class CategoriesController : ControllerBase
{
    private readonly CatalogueQueries _catalogue;
    private readonly IConfiguration _configuration;

    public CategoriesController(CatalogueQueries catalogue, IConfiguration configuration)
    {
        _catalogue = catalogue;
        _configuration = configuration;
    }

    /// <summary>
    /// Retrieves a list of all chemical element categories.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<CategoryResponseDto>), 200)]
    public async Task<IActionResult> GetAll(CancellationToken ct = default) =>
        Ok((await _catalogue.CategoriesAsync(ct)).Select(MapToDto).ToList());

    /// <summary>
    /// Retrieves a specific category by its slug (e.g. 'noble-gas').
    /// </summary>
    [HttpGet("{slug}")]
    [ProducesResponseType(typeof(CategoryResponseDto), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> GetBySlug(string slug, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(slug))
        {
            return SlugRequired();
        }

        return await _catalogue.FindCategoryAsync(slug, ct) is { } category ? Ok(MapToDto(category)) : CategoryNotFound(slug);
    }

    /// <summary>
    /// Retrieves all elements belonging to a specific category.
    /// </summary>
    [HttpGet("{slug}/elements")]
    [ResponseCache(Duration = 5)]
    [ProducesResponseType(typeof(PaginatedResponse<ElementResponseDto>), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> GetElements(
        string slug,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = PageRequest.DefaultSize,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(slug))
        {
            return SlugRequired();
        }

        if (await _catalogue.FindCategoryAsync(slug, ct) is not { } category)
        {
            return CategoryNotFound(slug);
        }

        var request = new PageRequest(page, pageSize);
        var baseUrl = GetBaseUrl();
        return Ok(request.Cut(
            await _catalogue.InCategoryAsync(category, ct),
            element => ElementDtoMapper.ToDto(element, baseUrl),
            targetPage => $"{baseUrl}/api/v1/categories/{slug}/elements?page={targetPage}&pageSize={request.PageSize}",
            minPages: 0));
    }

    private string GetBaseUrl() => PublicBaseUrl.Resolve(Request, _configuration);

    private ObjectResult SlugRequired() => Problem(detail: "Slug is required.", statusCode: StatusCodes.Status400BadRequest);

    private ObjectResult CategoryNotFound(string slug) =>
        Problem(detail: $"Category '{slug}' was not found.", statusCode: StatusCodes.Status404NotFound);

    private CategoryResponseDto MapToDto(ElementCategory category)
    {
        var baseUrl = GetBaseUrl();
        return new CategoryResponseDto
        {
            Id = category.Id,
            Name = category.Name,
            Slug = category.Slug,
            Description = category.Description,
            Links = new Dictionary<string, string>
            {
                { "self", $"{baseUrl}/api/v1/categories/{category.Slug}" },
                { "elements", $"{baseUrl}/api/v1/categories/{category.Slug}/elements" }
            }
        };
    }
}
