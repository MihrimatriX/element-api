using Element.Services.Identity.Core.Application;
using Element.Services.Identity.Core.DTOs;
using Element.Services.Identity.Core.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Element.Services.Identity.API.Controllers;

/// <summary>Lets a signed-in user issue, list and revoke the API keys that unlock the public market API.</summary>
[Authorize]
[ApiController]
[Route("api/v1/api-keys")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class ApiKeyController(ApiKeyService apiKeys) : ControllerBase
{
    /// <summary>
    /// Issues a new API key; the raw key appears only in this response.
    /// 401 when the session is stale, 409 at the active-key cap. Also prunes the caller's revoked keys down to the newest 20.
    /// </summary>
    [HttpPost("generate")]
    public async Task<IActionResult> GenerateKey([FromBody] GenerateKeyRequest request) =>
        await apiKeys.IssueAsync(User.RequireUserId(), User.GetSecurityStamp(), request.Description, request.RateLimitTps) switch
        {
            IssueKeyOutcome.Issued issued => Ok(new
            {
                Message = "API Key generated successfully. Please copy it now, it will not be shown again.",
                ApiKey = issued.RawKey,
                Details = ApiKeyResponseDto.FromEntity(issued.Key),
            }),
            IssueKeyOutcome.LimitReached => this.ProblemWithMessage(
                StatusCodes.Status409Conflict,
                $"En fazla {ApiKey.MaxActivePerAccount} etkin API anahtarı kullanabilirsin. Kullanmadıklarını iptal et."),
            _ => Unauthorized(),
        };

    /// <summary>Lists the caller's keys (masked, including revoked ones), newest first.</summary>
    [HttpGet]
    public async Task<IActionResult> GetUserKeys() =>
        Ok((await apiKeys.ListAsync(User.RequireUserId())).Select(ApiKeyResponseDto.FromEntity));

    /// <summary>Revokes one of the caller's keys; someone else's key is reported as not found.</summary>
    [HttpDelete("{id}")]
    public async Task<IActionResult> RevokeKey(Guid id) =>
        await apiKeys.RevokeAsync(User.RequireUserId(), id)
            ? Ok(new { Message = "API Key revoked successfully." })
            : Problem(detail: "API Key not found or does not belong to you.", statusCode: StatusCodes.Status404NotFound);
}
