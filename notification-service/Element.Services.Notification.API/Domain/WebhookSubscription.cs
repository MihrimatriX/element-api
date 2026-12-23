using System.Diagnostics.CodeAnalysis;

namespace Element.Services.Notification.API.Domain;

/// <summary>
/// One endpoint a customer registered: where to send, and the secret its deliveries are signed with. identity-service
/// owns the subscriptions; this is what a delivery needs of one.
/// </summary>
/// <param name="Id">Empty when identity-service is a version that does not send it.</param>
public sealed record WebhookSubscription(Guid Id, string Url, string Secret)
{
    /// <summary>
    /// The address to POST to, if it is one: an absolute https:// URL without user:password@. Where the host
    /// name leads is judged later, on the addresses it resolves to (<see cref="PublicAddress"/>).
    /// </summary>
    public bool TryGetDestination([NotNullWhen(true)] out Uri? destination) =>
        Uri.TryCreate(Url, UriKind.Absolute, out destination)
        && destination.Scheme == Uri.UriSchemeHttps
        && destination.UserInfo.Length == 0;

    /// <summary>The id only: the URL often holds a credential, and the secret is one.</summary>
    public override string ToString() => $"webhook {Id}";
}
