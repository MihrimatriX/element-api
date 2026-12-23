using Element.Services.Identity.Core.Application;
using Element.Services.Identity.Core.DTOs;
using Element.Services.Identity.Core.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Element.Services.Identity.API.Controllers;

/// <summary>Lets a signed-in user register HTTPS endpoints that receive price and order events.</summary>
[Authorize]
[ApiController]
[Route("api/v1/webhooks")]
public class WebhooksController(WebhookService webhooks) : ControllerBase
{
    /// <summary>
    /// Creates a subscription. Only public HTTPS URLs with a DNS host name and supported event names are accepted;
    /// an account may hold at most 10 active subscriptions (409 beyond that). 401 when the session is stale.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateWebhookRequest request) =>
        await webhooks.RegisterAsync(User.RequireUserId(), User.GetSecurityStamp(), request.Url, request.Secret, request.Events) switch
        {
            RegisterWebhookOutcome.Registered registered => Ok(ToDto(registered.Subscription)),
            RegisterWebhookOutcome.Incomplete => BadRequestProblem("url and secret are required."),
            RegisterWebhookOutcome.UnacceptableUrl => BadRequestProblem("Webhook URL must be public https with a DNS host name (no IP literal, localhost or credentials)."),
            RegisterWebhookOutcome.NoSupportedEvent => BadRequestProblem("events must include price.updated and/or order.updated."),
            RegisterWebhookOutcome.LimitReached => this.ProblemWithMessage(
                StatusCodes.Status409Conflict,
                $"En fazla {WebhookSubscription.MaxActivePerUser} webhook kaydedebilirsin. Kullanmadıklarını sil."),
            _ => Unauthorized(),
        };

    /// <summary>Lists the caller's active subscriptions, newest first; secrets are never returned.</summary>
    [HttpGet]
    public async Task<IActionResult> List() => Ok((await webhooks.ListAsync(User.RequireUserId())).Select(ToDto));

    /// <summary>Permanently deletes one of the caller's subscriptions; someone else's is reported as not found.</summary>
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id) =>
        await webhooks.RemoveAsync(User.RequireUserId(), id) ? Ok(new { Message = "Webhook removed." }) : NotFound();

    private ObjectResult BadRequestProblem(string detail) => Problem(detail: detail, statusCode: StatusCodes.Status400BadRequest);

    private static WebhookResponseDto ToDto(WebhookSubscription subscription) =>
        new(subscription.Id, subscription.Url, subscription.EventNames, subscription.CreatedAt);
}
