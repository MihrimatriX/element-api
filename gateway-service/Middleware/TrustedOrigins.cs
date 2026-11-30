using Microsoft.Net.Http.Headers;

namespace Element.Gateway.Middleware;

/// <summary>Where a request comes from, as far as the browser's own headers tell.</summary>
public enum RequestSource
{
    /// <summary>No browser header says anything: curl, a script, a server. Such a caller has no ambient cookies to abuse.</summary>
    NotABrowser,

    /// <summary>A page of the web app itself: the same origin as the API, or one of the allowed origins.</summary>
    Trusted,

    /// <summary>A page of some other site, or one that hides where it comes from.</summary>
    CrossOrigin,
}

/// <summary>
/// Tells a request of the web app from one that another site made the browser send (CSRF, ADR 0009). It reads
/// what a script in a page cannot set: <c>Sec-Fetch-Site</c> first, and <c>Origin</c> where a browser does
/// not send that (plain http on a host other than localhost). The allowed origins are the ones CORS allows.
/// </summary>
public sealed class TrustedOrigins
{
    private const string SecFetchSite = "Sec-Fetch-Site";

    private readonly HashSet<string> _origins;

    /// <summary>Takes the origins the web app is served from, e.g. <c>https://elements.example</c>.</summary>
    public TrustedOrigins(IEnumerable<string> origins)
    {
        _origins = new HashSet<string>(
            origins.Select(origin => origin.Trim().TrimEnd('/')).Where(origin => origin.Length > 0),
            StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Classifies the request by its <c>Sec-Fetch-Site</c> and <c>Origin</c> headers.</summary>
    public RequestSource Classify(HttpRequest request)
    {
        var fetchSite = request.Headers[SecFetchSite].ToString();
        var origin = request.Headers[HeaderNames.Origin].ToString();

        // "same-origin": the page and the API share an origin. "none": the user typed the address or used a
        // bookmark. A page of another site can cause neither.
        if (fetchSite.Equals("same-origin", StringComparison.OrdinalIgnoreCase)
            || fetchSite.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return RequestSource.Trusted;
        }

        if (fetchSite.Length == 0 && origin.Length == 0)
        {
            return RequestSource.NotABrowser;
        }

        // "same-site" and "cross-site" (the web app on another port or host), or a browser that only sends
        // Origin: the origin has to be one we serve the web app from. "null" (a sandboxed frame, a redirect
        // across origins) and an unknown Sec-Fetch-Site value are never in the list.
        return _origins.Contains(origin) ? RequestSource.Trusted : RequestSource.CrossOrigin;
    }
}
