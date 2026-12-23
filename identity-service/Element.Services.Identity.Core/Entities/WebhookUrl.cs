using System.Net;

namespace Element.Services.Identity.Core.Entities;

/// <summary>
/// Where a webhook is delivered: https and a public-looking DNS name. notification-service checks the resolved
/// addresses again when it connects; this turns the obvious internal targets away up front (IP literals,
/// localhost, Docker service names, credentials in the URL).
/// </summary>
public sealed record WebhookUrl
{
    private WebhookUrl(string value) => Value = value;

    /// <summary>The address as the user wrote it, without surrounding spaces.</summary>
    public string Value { get; }

    /// <summary>The address, or null when it is not one a webhook may be sent to.</summary>
    public static WebhookUrl? From(string? text)
    {
        var trimmed = text?.Trim();
        return IsAcceptable(trimmed) ? new WebhookUrl(trimmed!) : null;
    }

    public override string ToString() => Value;

    private static bool IsAcceptable(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0)
        {
            return false;
        }

        var host = uri.IdnHost.TrimEnd('.');
        return uri.HostNameType == UriHostNameType.Dns
            && host.Contains('.')
            && !IPAddress.TryParse(host, out _)
            && !host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
    }
}
