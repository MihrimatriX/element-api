namespace Element.Science;

/// <summary>
/// Gives every request an X-Request-Id (the caller's, or a new one), returns it and puts it in the log scope.
/// Same rule as the gateway, so one id follows a request through both.
/// </summary>
public sealed class RequestIdMiddleware(RequestDelegate next, ILogger<RequestIdMiddleware> logger)
{
    /// <summary>The header that carries the id in both directions.</summary>
    public const string HeaderName = "X-Request-Id";
    private const string LegacyHeaderName = "X-Correlation-Id";
    private const int MaxLength = 128;

    /// <summary>Resolves the id, then calls the next middleware inside a log scope that names it.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        var requestId = Resolve(context.Request);

        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = requestId;
            return Task.CompletedTask;
        });

        // Not "RequestId": ASP.NET opens a scope around every request with its own connection-based id under that name.
        using (logger.BeginScope("X-Request-Id:{XRequestId}", requestId))
            await next(context);
    }

    // Printable ASCII only: Kestrel refuses anything else in a response header, which would turn a good answer into a 500.
    private static string Resolve(HttpRequest request)
    {
        var incoming = (request.Headers[HeaderName].FirstOrDefault() ?? request.Headers[LegacyHeaderName].FirstOrDefault())?.Trim();
        if (string.IsNullOrEmpty(incoming) || incoming.Any(character => character is < ' ' or > '~'))
            return Guid.NewGuid().ToString("N");

        return incoming.Length > MaxLength ? incoming[..MaxLength] : incoming;
    }
}
