using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace Element.Shared.Http;

/// <summary>
/// The origin a client reaches this service under, for absolute links in an answer. The gateway writes the
/// X-Forwarded headers itself, so a client cannot choose them; it always says http, so set PUBLIC_API_BASE when
/// the public address is https.
/// </summary>
public static class PublicBaseUrl
{
    /// <summary>Returns the scheme and host, without a trailing slash: configured, else forwarded, else the request's own.</summary>
    public static string Resolve(HttpRequest request, IConfiguration configuration)
    {
        var configured = configuration["PUBLIC_API_BASE"];
        if (!string.IsNullOrWhiteSpace(configured))
            return configured.Trim().TrimEnd('/');

        var scheme = request.Headers["X-Forwarded-Proto"].FirstOrDefault() ?? request.Scheme;
        var host = request.Headers["X-Forwarded-Host"].FirstOrDefault() ?? request.Host.ToString();
        return $"{scheme}://{host}";
    }
}
