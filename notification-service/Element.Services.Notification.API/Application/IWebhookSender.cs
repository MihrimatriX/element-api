using Element.Services.Notification.API.Domain;

namespace Element.Services.Notification.API.Application;

/// <summary>Port: one attempt to deliver one message to one hook.</summary>
public interface IWebhookSender
{
    /// <summary>
    /// Makes one attempt. Whatever the receiver does wrong is an outcome, not an exception; only a cancelled
    /// <paramref name="ct"/> throws, so an attempt that a shutdown cut off is never mistaken for a finished one.
    /// </summary>
    Task<DeliveryOutcome> SendAsync(WebhookSubscription hook, WebhookMessage message, CancellationToken ct);
}

/// <summary>How one attempt ended.</summary>
public enum DeliveryOutcome
{
    /// <summary>The receiver answered 2xx.</summary>
    Delivered,

    /// <summary>No 2xx: another status, a timeout, no connection, or a destination that is not public. Another attempt may work.</summary>
    Failed,

    /// <summary>The URL may never receive a webhook (not https, or with credentials). Nothing was sent and nothing will be.</summary>
    NotAllowed,
}
