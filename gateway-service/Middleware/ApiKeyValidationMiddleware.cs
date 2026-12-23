using System.Diagnostics;
using System.Globalization;
using Element.Gateway.Adapters;
using Element.Gateway.Callers;
using Element.Shared.Http;
using Element.Shared.Sessions;
using Microsoft.Net.Http.Headers;
using Yarp.ReverseProxy.Model;

namespace Element.Gateway.Middleware;

/// <summary>
/// Decides who the caller is before YARP forwards a request, and what a backend gets to see of it.
/// <list type="bullet">
/// <item>Routes marked <c>Metadata.RequireApiKey</c> need a caller: the X-API-Key header of a script, or the
/// access cookie of the web app's session (ADR 0009). On success the caller's user id and the internal service
/// key are forwarded to the backend.</item>
/// <item>Routes marked <c>Metadata.ForwardSession = "true"</c> (identity-service) get the access cookie as an
/// <c>Authorization: Bearer</c> header; identity-service checks it like any Bearer token.</item>
/// <item>No other backend ever sees the session cookies or the Authorization header, and none sees an API key.</item>
/// </list>
/// The checks themselves are in <c>Callers</c>; this class only translates between them and HTTP.
/// </summary>
public sealed class ApiKeyValidationMiddleware
{
    private const string RequireApiKeyMetadataKey = "RequireApiKey";
    private const string ForwardSessionMetadataKey = "ForwardSession";
    private const string ApiKeyHeaderName = "X-API-Key";
    private const string UserIdHeaderName = "X-User-Id";
    // Same name is used for the config key and the header the backends check.
    private const string InternalApiKeyName = "INTERNAL_API_KEY";

    // Removed from every request, on every route: the first two are trusted by the backends as "set by the
    // gateway", and the third is a credential that only the gateway checks.
    private static readonly string[] NeverForwarded = [UserIdHeaderName, InternalApiKeyName, ApiKeyHeaderName];

    private readonly RequestDelegate _next;
    private readonly ApiKeyAuthenticator _apiKeys;
    private readonly SessionAuthenticator _sessions;
    private readonly SessionTokenReader _sessionTokens;
    private readonly string? _internalApiKey;

    public ApiKeyValidationMiddleware(
        RequestDelegate next,
        ApiKeyAuthenticator apiKeys,
        SessionAuthenticator sessions,
        SessionTokenReader sessionTokens,
        IConfiguration configuration)
    {
        _next = next;
        _apiKeys = apiKeys;
        _sessions = sessions;
        _sessionTokens = sessionTokens;
        _internalApiKey = configuration[InternalApiKeyName];
    }

    /// <summary>
    /// Strips what no backend may get, hands the session to identity-service routes, passes public routes
    /// through without credentials, and for protected routes rejects a caller without a valid API key or
    /// session with a JSON problem or enriches the request and continues.
    /// </summary>
    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        var apiKey = request.Headers[ApiKeyHeaderName].ToString();
        foreach (var header in NeverForwarded)
            request.Headers.Remove(header);

        var routeMetadata = context.GetEndpoint()?.Metadata.GetMetadata<RouteModel>()?.Config.Metadata;
        var needsCaller = NeedsCaller(routeMetadata);

        if (!needsCaller && ForwardsSession(routeMetadata))
        {
            ForwardSessionAsBearer(request);
            await _next(context);
            return;
        }

        // The session is between the browser, the gateway and identity-service. Other backends get the
        // caller's id from the gateway and have no use for the tokens.
        var accessToken = request.Cookies[WebSession.AccessCookieName];
        request.Headers.Remove(HeaderNames.Cookie);
        request.Headers.Remove(HeaderNames.Authorization);

        if (!needsCaller)
        {
            await _next(context);
            return;
        }

        // Neither credential populates HttpContext.User. Shared response
        // caches therefore cannot safely infer that wallet/order data is private.
        context.Response.Headers.CacheControl = "private, no-store";

        // An API key that was sent wins: the caller chose it. Without one the web session is tried, and a
        // caller with neither gets the API key message, which is what a script needs to read.
        var check = apiKey.Length == 0 && !string.IsNullOrEmpty(accessToken)
            ? await _sessions.CheckAsync(await _sessionTokens.ReadAsync(accessToken))
            : await _apiKeys.CheckAsync(apiKey, context.RequestAborted);

        if (check is not CallerCheck.Accepted caller)
        {
            await RefuseAsync(context, check);
            return;
        }

        WriteUsage(context.Response, caller.Usage);
        request.Headers[UserIdHeaderName] = caller.UserId.ToString();
        request.Headers[InternalApiKeyName] = _internalApiKey;

        await _next(context);
    }

    /// <summary>The status and the message of each refusal. A new kind of refusal has to be given its answer here.</summary>
    public static (int Status, string Detail) Describe(CallerCheck refusal) => refusal switch
    {
        CallerCheck.KeyMissing => (StatusCodes.Status401Unauthorized,
            "API Key is missing. Please provide it in the 'X-API-Key' header."),
        CallerCheck.KeyMalformed => (StatusCodes.Status400BadRequest,
            "API Key format is invalid. It should start with 'ele_live_' followed by 32 characters."),
        CallerCheck.KeyInvalid => (StatusCodes.Status401Unauthorized, "API Key is invalid or inactive."),
        // A 401 tells the web app to renew the session, or to sign in again when that fails too.
        CallerCheck.SessionEnded => (StatusCodes.Status401Unauthorized, "Session expired. Sign in again."),
        CallerCheck.QuotaExceeded => (StatusCodes.Status429TooManyRequests, "Rate limit exceeded. Too many requests."),
        CallerCheck.IdentityUnavailable => (StatusCodes.Status503ServiceUnavailable,
            "The API key cannot be checked right now. Try again in a few seconds."),
        CallerCheck.CallerStoreUnavailable => (StatusCodes.Status503ServiceUnavailable,
            "The gateway cannot check callers right now. Try again in a few seconds."),
        _ => throw new UnreachableException($"{refusal.GetType().Name} is not a refusal this gateway can answer."),
    };

    private static Task RefuseAsync(HttpContext context, CallerCheck refusal)
    {
        if (refusal is CallerCheck.QuotaExceeded { Usage: var usage })
        {
            WriteUsage(context.Response, usage);
            context.Response.Headers.RetryAfter = "1"; // the quota is per second
        }

        var (status, detail) = Describe(refusal);
        // Nothing is wrong with the caller then; a script that reads "Authentication Failed" would stop trying.
        if (status == StatusCodes.Status503ServiceUnavailable)
            return AwayProblem.WriteAsync(context, status, detail);

        return ProblemResponse.WriteAsync(context, status, "Authentication Failed", detail);
    }

    private static void WriteUsage(HttpResponse response, QuotaUsage usage)
    {
        response.Headers["X-RateLimit-Limit"] = usage.Limit.ToString(CultureInfo.InvariantCulture);
        response.Headers["X-RateLimit-Remaining"] = usage.Remaining.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// identity-service authenticates with a Bearer token. The web app has none to send, its token is in a
    /// cookie that scripts cannot read, so the gateway moves it into the header. A request that brings its
    /// own Authorization header keeps it. The cookies travel on: the session endpoints read the refresh cookie.
    /// </summary>
    private static void ForwardSessionAsBearer(HttpRequest request)
    {
        var accessToken = request.Cookies[WebSession.AccessCookieName];
        if (!string.IsNullOrEmpty(accessToken) && !request.Headers.ContainsKey(HeaderNames.Authorization))
        {
            request.Headers.Authorization = $"Bearer {accessToken}";
        }
    }

    // The two markers read their value in opposite ways so that a slip costs access, never protection: a route
    // that names RequireApiKey is protected unless it says "false" ("True", which is what a JSON true becomes,
    // protects it), and a session is only handed on for a clear "true".
    private static bool NeedsCaller(IReadOnlyDictionary<string, string>? routeMetadata) =>
        routeMetadata?.TryGetValue(RequireApiKeyMetadataKey, out var value) == true
        && !value.Equals("false", StringComparison.OrdinalIgnoreCase);

    private static bool ForwardsSession(IReadOnlyDictionary<string, string>? routeMetadata) =>
        routeMetadata?.TryGetValue(ForwardSessionMetadataKey, out var value) == true
        && value.Equals("true", StringComparison.OrdinalIgnoreCase);
}
