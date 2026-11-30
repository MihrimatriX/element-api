using System.Text.Json;
using Element.Gateway.Middleware.ApiKeyValidation;
using Element.Gateway.Middleware.Sessions;
using Element.Shared.Sessions;
using Microsoft.Net.Http.Headers;
using StackExchange.Redis;
using Yarp.ReverseProxy.Model;

namespace Element.Gateway.Middleware;

/// <summary>
/// Decides who the caller is before YARP forwards a request.
/// <list type="bullet">
/// <item>Routes marked <c>Metadata.RequireApiKey = "true"</c> need a caller: the X-API-Key header of a script,
/// or the access cookie of the web app's session (ADR 0009). On success the caller's user id and the internal
/// service key are forwarded to the backend.</item>
/// <item>Routes marked <c>Metadata.ForwardSession = "true"</c> (identity-service) get the access cookie as an
/// <c>Authorization: Bearer</c> header; identity-service checks it like any Bearer token.</item>
/// <item>No other backend ever sees the session cookies.</item>
/// </list>
/// </summary>
public class ApiKeyValidationMiddleware
{
    private const string RequireApiKeyMetadataKey = "RequireApiKey";
    private const string ForwardSessionMetadataKey = "ForwardSession";
    private const string ApiKeyHeaderName = "X-API-Key";
    private const string UserIdHeaderName = "X-User-Id";
    // Same name is used for the config key and the header the backends check.
    private const string InternalApiKeyName = "INTERNAL_API_KEY";

    private readonly RequestDelegate _next;
    private readonly IConnectionMultiplexer _redisMultiplexer;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;
    private readonly SessionTokenReader _sessionTokens;

    public ApiKeyValidationMiddleware(
        RequestDelegate next,
        IConnectionMultiplexer redisMultiplexer,
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration,
        SessionTokenReader sessionTokens)
    {
        _next = next;
        _redisMultiplexer = redisMultiplexer;
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
        _sessionTokens = sessionTokens;
    }

    /// <summary>
    /// Headers downstream services trust as "set by the gateway". A client must never be able to send them,
    /// on any route — not only the protected routes that overwrite them below.
    /// </summary>
    internal static readonly string[] TrustedHeaders = [UserIdHeaderName, InternalApiKeyName];

    /// <summary>
    /// Strips client-supplied trusted headers on every route, hands the session to identity-service routes,
    /// passes public routes through without cookies, and for protected routes rejects a caller without a valid
    /// API key or session with a JSON problem or enriches the request and continues.
    /// </summary>
    public async Task InvokeAsync(HttpContext context)
    {
        foreach (var header in TrustedHeaders)
            context.Request.Headers.Remove(header);

        var routeMetadata = context.GetEndpoint()?.Metadata.GetMetadata<RouteModel>()?.Config.Metadata;

        if (IsMarked(routeMetadata, ForwardSessionMetadataKey))
        {
            ForwardSessionAsBearer(context.Request);
            await _next(context);
            return;
        }

        var accessToken = context.Request.Cookies[WebSession.AccessCookieName];
        // The session is between the browser, the gateway and identity-service. Other backends get the
        // caller's id from the gateway and have no use for the tokens.
        context.Request.Headers.Remove(HeaderNames.Cookie);

        if (!IsMarked(routeMetadata, RequireApiKeyMetadataKey))
        {
            await _next(context);
            return;
        }

        // Neither credential populates HttpContext.User. Shared response
        // caches therefore cannot safely infer that wallet/order data is private.
        context.Response.Headers.CacheControl = "private, no-store";

        // An API key that was sent wins: the caller chose it. Without one the web session is tried, and a
        // caller with neither gets the API key message, which is what a script needs to read.
        context.Request.Headers.TryGetValue(ApiKeyHeaderName, out var apiKeyValues);
        var apiKey = apiKeyValues.ToString();
        var (isValid, validation) = apiKey.Length == 0 && !string.IsNullOrEmpty(accessToken)
            ? await SessionValidator.ValidateAsync(context, accessToken, _sessionTokens, _redisMultiplexer)
            : await ApiKeyValidator.ValidateApiKeyAsync(
                context, apiKey, _redisMultiplexer, _httpClientFactory, _configuration);

        if (!isValid)
        {
            await WriteAuthenticationProblemAsync(context, validation);
            return;
        }

        context.Request.Headers[UserIdHeaderName] = validation.UserId.ToString();
        context.Request.Headers[InternalApiKeyName] = _configuration[InternalApiKeyName];

        await _next(context);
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

    private static bool IsMarked(IReadOnlyDictionary<string, string>? routeMetadata, string key) =>
        routeMetadata?.TryGetValue(key, out var value) == true && value == "true";

    private static async Task WriteAuthenticationProblemAsync(HttpContext context, ApiKeyValidationContext validation)
    {
        context.Response.StatusCode = validation.StatusCode;
        context.Response.ContentType = "application/problem+json";

        // Same RFC 7807 shape as every other error of the API: camelCase, instance as a plain path.
        var problemDetails = new
        {
            Type = "https://httpstatuses.com/" + validation.StatusCode,
            Title = "Authentication Failed",
            Status = validation.StatusCode,
            Detail = validation.ErrorMessage,
            Instance = context.Request.Path.Value,
        };

        await context.Response.WriteAsync(JsonSerializer.Serialize(problemDetails, JsonSerializerOptions.Web));
    }
}
