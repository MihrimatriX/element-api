using Element.Services.Notification.API.Application;
using Element.Services.Notification.API.Domain;

namespace Element.Services.Notification.API.Infrastructure;

/// <summary>
/// Reads the subscriptions from identity-service's internal list and translates its rows into this service's
/// words. A failed request throws. For a customer's event MassTransit then retries and at last parks the event in
/// notification-order-updates_error instead of losing it silently; a broadcast ends its round.
/// </summary>
public sealed class IdentitySubscriptionDirectory(IHttpClientFactory clients) : ISubscriptionDirectory
{
    /// <summary>Named HttpClient with identity-service's address and the internal key (see <see cref="WebhookDelivery"/>).</summary>
    public const string ClientName = "webhooks-internal";

    public Task<IReadOnlyList<WebhookSubscription>> OfCustomerAsync(string eventName, Guid customerId, CancellationToken ct) =>
        ReadAsync($"event={Uri.EscapeDataString(eventName)}&customerId={customerId}", ct);

    public Task<IReadOnlyList<WebhookSubscription>> PageAsync(string eventName, Guid? after, int limit, CancellationToken ct) =>
        ReadAsync($"event={Uri.EscapeDataString(eventName)}&limit={limit}{(after is null ? "" : $"&after={after}")}", ct);

    private async Task<IReadOnlyList<WebhookSubscription>> ReadAsync(string query, CancellationToken ct)
    {
        var rows = await clients.CreateClient(ClientName).GetFromJsonAsync<List<Row>>($"api/v1/internal/webhooks?{query}", ct) ?? [];
        return rows.ConvertAll(row => new WebhookSubscription(row.Id, row.Url ?? "", row.Secret ?? ""));
    }

    /// <summary>One row of the list; a version of identity-service from before paging sends no id.</summary>
    private sealed record Row(Guid Id, string? Url, string? Secret);
}
