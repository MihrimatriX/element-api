using Element.Services.Identity.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Element.Services.Identity.API.Controllers;

/// <summary>Service-to-service endpoint the notification service calls to find the webhooks to deliver for an event.</summary>
[ApiController]
[Route("api/v1/internal/webhooks")]
public class InternalWebhooksController(IdentityAppDbContext database, IConfiguration configuration) : ControllerBase
{
    private const string OrderUpdatedEvent = "order.updated";

    /// <summary>Rows in one page when the caller does not ask for a size.</summary>
    public const int DefaultPageSize = 100;

    /// <summary>The largest page a caller can ask for.</summary>
    public const int MaxPageSize = 200;

    /// <summary>
    /// Lists one page of the active subscriptions (id, URL, signing secret, events) for an event, ordered by id;
    /// requires the INTERNAL_API_KEY header. The next page starts after the last id of this one
    /// (<paramref name="after"/>); a page shorter than <paramref name="limit"/> is the last one.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string? @event,
        [FromQuery] Guid? customerId,
        [FromQuery] Guid? after,
        [FromQuery] int? limit)
    {
        if (!InternalApiKey.IsAuthorized(Request, configuration))
        {
            return Unauthorized();
        }

        var subscriptions = database.WebhookSubscriptions
            .AsNoTracking()
            .Where(subscription => subscription.IsActive);

        // An order belongs to one customer, so its updates may only reach that customer's endpoints.
        if (@event == OrderUpdatedEvent)
        {
            if (customerId is null || customerId == Guid.Empty)
            {
                return Ok(Array.Empty<object>());
            }

            subscriptions = subscriptions.Where(subscription => subscription.UserId == customerId);
        }

        if (!string.IsNullOrWhiteSpace(@event))
        {
            var normalizedEvent = @event.Trim().ToLowerInvariant();
            subscriptions = subscriptions.Where(subscription => subscription.Events.ToLower().Contains(normalizedEvent));
        }

        // Keyset paging on the primary key: a page costs the same wherever it starts, and a subscription
        // added or removed while the caller walks the pages cannot put a row into two pages.
        if (after is { } lastSeen)
        {
            subscriptions = subscriptions.Where(subscription => subscription.Id.CompareTo(lastSeen) > 0);
        }

        var rows = await subscriptions
            .OrderBy(subscription => subscription.Id)
            .Take(PageSize(limit))
            .Select(subscription => new { subscription.Id, subscription.Url, subscription.Secret, events = subscription.Events })
            .ToListAsync();
        return Ok(rows);
    }

    /// <summary>The page size for a requested <paramref name="limit"/>: the default when absent, otherwise between 1 and <see cref="MaxPageSize"/>.</summary>
    public static int PageSize(int? limit) => limit is { } requested ? Math.Clamp(requested, 1, MaxPageSize) : DefaultPageSize;
}
