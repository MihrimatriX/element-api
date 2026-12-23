using Element.Shared.Events;

namespace Element.Services.Notification.API.Contracts;

/// <summary>
/// The signed body of one "order.updated" webhook. Property names are sent as written here: customers read them.
/// </summary>
/// <param name="ErrorMessage">Why the order failed; null otherwise.</param>
/// <param name="TrackingNumber">Set once the order has shipped.</param>
/// <param name="Timestamp">When the body was built, in unix seconds: receivers reject stale or replayed deliveries.</param>
public sealed record OrderUpdatedPayload(Guid OrderId, string Status, string? ErrorMessage, string? TrackingNumber, long Timestamp)
{
    /// <summary>The name of the webhook event.</summary>
    public const string EventName = "order.updated";

    public static OrderUpdatedPayload From(UpdateOrderStatusEvent update, DateTimeOffset now) =>
        new(update.OrderId, update.Status, update.ErrorMessage, update.TrackingNumber, now.ToUnixTimeSeconds());
}
