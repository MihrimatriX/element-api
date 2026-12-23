using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Element.Shared.Middleware;

/// <summary>
/// Gives every request one X-Request-Id: the caller's, or a new one. It is written to the request (the gateway
/// forwards it, so every service behind it sees the same id), to the response, and to every log line of the
/// request, which makes it the key that joins the logs of the services (ADR 0001).
/// </summary>
public sealed class CorrelationIdMiddleware
{
    /// <summary>The header that carries the id in both directions.</summary>
    public const string HeaderName = "X-Request-Id";
    private const string LegacyHeaderName = "X-Correlation-Id";
    private const string LogPropertyName = "RequestId";
    private const int MaxRequestIdLength = 128;

    private readonly RequestDelegate _next;
    private readonly ILogger<CorrelationIdMiddleware> _logger;

    public CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    /// <summary>Resolves the request id, writes it to the request and response headers and the log scope, then calls the next middleware.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        var requestId = ResolveRequestId(context.Request);

        context.Request.Headers[HeaderName] = requestId;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = requestId;
            return Task.CompletedTask;
        });

        // A logger scope, not Serilog's LogContext: ASP.NET opens a scope that also names a RequestId (Kestrel's
        // own), and for lines written through ILogger a scope beats the LogContext. The innermost scope wins.
        using (_logger.BeginScope(new KeyValuePair<string, object>[] { new(LogPropertyName, requestId) }))
            await _next(context);
    }

    // Reuses the caller's id, trimmed and capped so a client cannot flood the logs, or mints a new one. Printable
    // ASCII only: Kestrel refuses anything else in a response header, which would turn a good answer into a 500.
    private static string ResolveRequestId(HttpRequest request)
    {
        var incomingId = (request.Headers[HeaderName].FirstOrDefault()
            ?? request.Headers[LegacyHeaderName].FirstOrDefault())?.Trim();

        if (string.IsNullOrEmpty(incomingId) || incomingId.Any(character => character is < ' ' or > '~'))
            return Guid.NewGuid().ToString("N");

        return incomingId.Length > MaxRequestIdLength
            ? incomingId[..MaxRequestIdLength]
            : incomingId;
    }
}
