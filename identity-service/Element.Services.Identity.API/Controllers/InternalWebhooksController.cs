using Element.Services.Identity.Core.Application;
using Microsoft.AspNetCore.Mvc;

namespace Element.Services.Identity.API.Controllers;

/// <summary>Service-to-service endpoint the notification service calls to find the webhooks to deliver for an event.</summary>
[ApiController]
[RequireInternalApiKey]
[Route("api/v1/internal/webhooks")]
public class InternalWebhooksController(WebhookService webhooks) : ControllerBase
{
    /// <summary>
    /// Lists one page of the active subscriptions (id, URL, signing secret, events) for an event, ordered by id.
    /// The next page starts after the last id of this one (<paramref name="after"/>); a page shorter than
    /// <paramref name="limit"/> (100 unless asked otherwise, at most 200) is the last one. Subscriptions to
    /// order.updated are listed for one customer only.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string? @event,
        [FromQuery] Guid? customerId,
        [FromQuery] Guid? after,
        [FromQuery] int? limit)
    {
        var page = await webhooks.PageForEventAsync(@event, customerId, after, limit);
        return Ok(page.Select(subscription => new { subscription.Id, subscription.Url, subscription.Secret, events = subscription.Events }));
    }
}
