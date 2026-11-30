using Element.Services.Identity.Core.DTOs;
using Element.Services.Identity.Core.Entities;
using Element.Services.Identity.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Element.Services.Identity.API.Controllers;

/// <summary>Lets a signed-in user register HTTPS endpoints that receive price and order events.</summary>
[Authorize]
[ApiController]
[Route("api/v1/webhooks")]
public class WebhooksController(IdentityAppDbContext database) : ControllerBase
{
    private const string InvalidUserMessage = "Invalid user identification in token.";

    /// <summary>
    /// Creates a subscription. Only public HTTPS URLs with a DNS host name and supported event names are accepted;
    /// an account may hold at most 10 active subscriptions (409 beyond that).
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateWebhookRequest request)
    {
        if (User.GetUserId() is not Guid userId)
        {
            return Problem(detail: InvalidUserMessage, statusCode: StatusCodes.Status401Unauthorized);
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Url) || string.IsNullOrWhiteSpace(request.Secret))
        {
            return Problem(detail: "url and secret are required.", statusCode: StatusCodes.Status400BadRequest);
        }

        if (!WebhookSubscription.IsAcceptableUrl(request.Url.Trim()))
        {
            return Problem(detail: "Webhook URL must be public https with a DNS host name (no IP literal, localhost or credentials).", statusCode: StatusCodes.Status400BadRequest);
        }

        var events = WebhookSubscription.SupportedEventsIn(request.Events);
        if (events.Length == 0)
        {
            return Problem(detail: "events must include price.updated and/or order.updated.", statusCode: StatusCodes.Status400BadRequest);
        }

        await using var transaction = await database.Database.BeginTransactionAsync();

        // Per-account lock (as in API-key issuance) so the cap holds under concurrent requests.
        await database.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"AspNetUsers\" WHERE \"Id\" = {userId} FOR UPDATE");
        var activeSubscriptionCount = await database.WebhookSubscriptions
            .CountAsync(subscription => subscription.UserId == userId && subscription.IsActive);
        if (!WebhookSubscription.CanAddAnother(activeSubscriptionCount))
        {
            return this.ProblemWithMessage(
                StatusCodes.Status409Conflict,
                $"En fazla {WebhookSubscription.MaxActivePerUser} webhook kaydedebilirsin. Kullanmadıklarını sil.");
        }

        var subscription = WebhookSubscription.Create(userId, request.Url, request.Secret, events, DateTime.UtcNow);
        database.WebhookSubscriptions.Add(subscription);
        await database.SaveChangesAsync();
        await transaction.CommitAsync();

        return Ok(ToDto(subscription));
    }

    /// <summary>Lists the caller's active subscriptions, newest first; secrets are never returned.</summary>
    [HttpGet]
    public async Task<IActionResult> List()
    {
        if (User.GetUserId() is not Guid userId)
        {
            return Problem(detail: InvalidUserMessage, statusCode: StatusCodes.Status401Unauthorized);
        }

        var subscriptions = await database.WebhookSubscriptions
            .AsNoTracking()
            .Where(subscription => subscription.UserId == userId && subscription.IsActive)
            .OrderByDescending(subscription => subscription.CreatedAt)
            .ToListAsync();
        return Ok(subscriptions.Select(ToDto));
    }

    /// <summary>Permanently deletes one of the caller's subscriptions; someone else's is reported as not found.</summary>
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        if (User.GetUserId() is not Guid userId)
        {
            return Problem(detail: InvalidUserMessage, statusCode: StatusCodes.Status401Unauthorized);
        }

        // Hard delete: drops the signing secret and stops create/delete loops from growing the table.
        var deletedCount = await database.WebhookSubscriptions
            .Where(webhook => webhook.Id == id && webhook.UserId == userId)
            .ExecuteDeleteAsync();
        if (deletedCount == 0)
        {
            return NotFound();
        }

        return Ok(new { Message = "Webhook removed." });
    }

    private static WebhookResponseDto ToDto(WebhookSubscription subscription)
    {
        var events = subscription.Events.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new WebhookResponseDto(subscription.Id, subscription.Url, events, subscription.CreatedAt);
    }
}
