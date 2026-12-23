using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Element.Services.Notification.API.Domain;

/// <summary>
/// What every subscriber of one event receives. The body is serialized once: the text that is signed is the text
/// that is sent. The delivery id stays the same for every attempt and every redelivery, outside the signed body,
/// so a receiver can drop the repeats that at-least-once delivery produces.
/// </summary>
public sealed record WebhookMessage
{
    /// <param name="eventName">The webhook event, such as "order.updated".</param>
    /// <param name="payload">The body; its property names are sent as they are written in the type.</param>
    /// <param name="deliveryId">The id of the broker message behind it; a new id when that has none.</param>
    public WebhookMessage(string eventName, object payload, Guid? deliveryId)
    {
        EventName = eventName;
        Body = JsonSerializer.Serialize(payload);
        DeliveryId = deliveryId ?? Guid.NewGuid();
    }

    public string EventName { get; }

    public string Body { get; }

    public Guid DeliveryId { get; }

    /// <summary>Lowercase hex HMAC-SHA256 of the body's bytes, keyed with the subscriber's secret.</summary>
    public string SignatureFor(WebhookSubscription subscriber) => Convert.ToHexStringLower(
        HMACSHA256.HashData(Encoding.UTF8.GetBytes(subscriber.Secret), Encoding.UTF8.GetBytes(Body)));
}
