namespace Element.Services.Notification.API.Webhooks;

/// <summary>
/// What one <see cref="WebhookFanout.BroadcastAsync"/> did: how many subscribed hooks it saw, how many of
/// their deliveries failed, how many were left out because they keep failing, and whether it reached the
/// last subscription page (<paramref name="Complete"/> is false when a page could not be read).
/// </summary>
public readonly record struct BroadcastResult(int Hooks, int Failed, int Paused, bool Complete);
