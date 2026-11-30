using System.Text.Json;
using Element.Shared.Sessions;

namespace Element.Gateway.Middleware;

/// <summary>
/// Stops cross-site request forgery now that the web session travels in cookies (ADR 0009). A request that
/// changes something (any method but GET, HEAD and OPTIONS) is refused with 403 when
/// <list type="bullet">
/// <item>the browser says it comes from a page of another site, whatever it carries; or</item>
/// <item>it carries a session cookie and nothing says where it comes from. Every browser the web app runs in
/// names the source of such a request, so this is not the web app. A script signs in with an API key or a
/// Bearer token and needs no cookie.</item>
/// </list>
/// The cookies are <c>SameSite=Strict</c> as well; this check also covers what that leaves open: another
/// origin of the same site, and a sign-in request made on someone's behalf, which carries no cookie yet.
/// </summary>
public class CrossOriginGuardMiddleware
{
    private const string OtherSiteDetail =
        "This request changes data and comes from a web page that is not allowed to use this API.";

    private const string UnknownSourceDetail =
        "A request that carries the session cookie and changes data must come from the web app. "
        + "Scripts authenticate with an API key (X-API-Key) or a Bearer token and send no cookie.";

    private readonly RequestDelegate _next;
    private readonly TrustedOrigins _origins;

    public CrossOriginGuardMiddleware(RequestDelegate next, TrustedOrigins origins)
    {
        _next = next;
        _origins = origins;
    }

    /// <summary>Lets safe requests and requests of the web app through, and answers the rest with a 403 problem.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        if (IsSafe(request.Method))
        {
            await _next(context);
            return;
        }

        var source = _origins.Classify(request);
        if (source == RequestSource.CrossOrigin)
        {
            await WriteForbiddenAsync(context, OtherSiteDetail);
            return;
        }

        if (source == RequestSource.NotABrowser && CarriesSessionCookie(request))
        {
            await WriteForbiddenAsync(context, UnknownSourceDetail);
            return;
        }

        await _next(context);
    }

    /// <summary>True when the browser sent one of the two session cookies.</summary>
    internal static bool CarriesSessionCookie(HttpRequest request) =>
        request.Cookies.ContainsKey(WebSession.AccessCookieName)
        || request.Cookies.ContainsKey(WebSession.RefreshCookieName);

    private static bool IsSafe(string method) =>
        HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);

    private static async Task WriteForbiddenAsync(HttpContext context, string detail)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentType = "application/problem+json";
        context.Response.Headers.CacheControl = "no-store";

        var problemDetails = new
        {
            Type = "https://httpstatuses.com/403",
            Title = "Cross-Origin Request Refused",
            Status = StatusCodes.Status403Forbidden,
            Detail = detail,
            Instance = context.Request.Path.Value,
        };

        await context.Response.WriteAsync(JsonSerializer.Serialize(problemDetails, JsonSerializerOptions.Web));
    }
}
