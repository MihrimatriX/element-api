using System.Text;
using Element.Services.Notification.API.Application;
using Element.Services.Notification.API.Domain;

namespace Element.Services.Notification.API.Infrastructure;

/// <summary>POSTs a signed message to a hook. A destination that is not public is refused while connecting (<see cref="PublicOnlyConnector"/>).</summary>
public sealed class HttpWebhookSender(IHttpClientFactory clients, ILogger<HttpWebhookSender> logger) : IWebhookSender
{
    /// <summary>Named HttpClient that only connects to public addresses (see <see cref="WebhookDelivery"/>).</summary>
    public const string ClientName = "webhooks";

    private const string SignatureHeader = "X-Element-Signature";
    private const string EventHeader = "X-Element-Event";
    private const string DeliveryHeader = "X-Element-Delivery";

    public async Task<DeliveryOutcome> SendAsync(WebhookSubscription hook, WebhookMessage message, CancellationToken ct)
    {
        if (!hook.TryGetDestination(out var destination))
        {
            return DeliveryOutcome.NotAllowed;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, destination);
            request.Content = new StringContent(message.Body, Encoding.UTF8, "application/json");
            request.Headers.TryAddWithoutValidation(SignatureHeader, message.SignatureFor(hook));
            request.Headers.TryAddWithoutValidation(EventHeader, message.EventName);
            request.Headers.TryAddWithoutValidation(DeliveryHeader, message.DeliveryId.ToString());

            // Headers only: the body is never read, so a receiver cannot make us buffer an unbounded response.
            using var response = await clients.CreateClient(ClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            return response.IsSuccessStatusCode ? DeliveryOutcome.Delivered : DeliveryOutcome.Failed;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Host only: the path/query of a webhook URL is often itself a credential.
            logger.LogWarning(ex, "Webhook POST to {Host} failed", destination.Host);
            return DeliveryOutcome.Failed;
        }
    }
}
