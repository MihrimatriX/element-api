using Element.Services.Identity.Core.Application;
using Element.Services.Identity.Core.DTOs;
using Microsoft.AspNetCore.Mvc;

namespace Element.Services.Identity.API.Controllers;

/// <summary>Service-to-service endpoint the gateway calls to resolve a raw API key into its owner and rate limit.</summary>
[ApiController]
[RequireInternalApiKey]
[Route("api/v1/internal/api-keys")]
public class InternalKeysController(ApiKeyService apiKeys) : ControllerBase
{
    /// <summary>Whose key this is. 401 when it is nobody's or no longer active.</summary>
    [HttpPost("validate")]
    public async Task<IActionResult> ValidateKey([FromBody] ValidateKeyRequest request)
    {
        var apiKey = await apiKeys.ValidateAsync(request.RawKey);
        if (apiKey is null)
        {
            return Problem(detail: "Invalid or inactive API Key.", statusCode: StatusCodes.Status401Unauthorized);
        }

        return Ok(ApiKeyResponseDto.FromEntity(apiKey));
    }
}
