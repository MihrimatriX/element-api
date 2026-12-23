using Element.Shared.Database;
using Element.Shared.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Element.Shared.Middleware;

/// <summary>
/// Last-resort catch: logs any unhandled exception and returns a JSON 500 problem instead of an HTML error page.
/// A database that is away, or data that is not there in time, is a 503 with Retry-After: the same request works later.
/// A client that left (499) and a request nobody could read (400, 413 ...) are not reported as server failures.
/// </summary>
public class ExceptionHandlingMiddleware
{
    private const string RetryAfterSeconds = "5";

    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;
    private readonly IHostEnvironment _environment;

    public ExceptionHandlingMiddleware(
        RequestDelegate next,
        ILogger<ExceptionHandlingMiddleware> logger,
        IHostEnvironment environment)
    {
        _next = next;
        _logger = logger;
        _environment = environment;
    }

    /// <summary>Runs the rest of the pipeline; on an exception writes the problem body unless the response has already started.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The client hung up mid-request: nobody is left to answer and nothing failed on our side.
            // 499 (nginx's "client closed request") keeps these out of the 5xx count in the request log.
            if (!context.Response.HasStarted)
                context.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
        }
        catch (BadHttpRequestException ex) when (!context.Response.HasStarted)
        {
            // The request itself cannot be read: cut off, malformed or larger than allowed. That is the caller's
            // to fix, so it gets the server's own status for it and does not count as a failure of ours.
            context.Response.Clear();
            await ProblemResponse.WriteAsync(
                context, ex.StatusCode, ReasonPhrases.GetReasonPhrase(ex.StatusCode), ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled exception for {Method} {Path}", context.Request.Method, context.Request.Path);

            // Headers are already on the wire; we cannot replace the response, so let the server abort it.
            if (context.Response.HasStarted)
                throw;

            // Drop headers set before the throw (e.g. [ResponseCache] Cache-Control): an error must not be cached.
            context.Response.Clear();
            if (ex is TimeoutException || DatabaseOutage.Caused(ex))
            {
                context.Response.Headers.RetryAfter = RetryAfterSeconds;
                await ProblemResponse.WriteAsync(
                    context,
                    StatusCodes.Status503ServiceUnavailable,
                    "Service Unavailable",
                    "The data cannot be read or changed right now. Try again in a few seconds.");
                return;
            }

            await ProblemResponse.WriteAsync(
                context,
                StatusCodes.Status500InternalServerError,
                "Internal Server Error",
                // Exception messages can leak internals, so they are shown only in Development.
                _environment.IsDevelopment() ? ex.Message : "An unexpected error occurred.");
        }
    }
}

/// <summary>Registration helper for <see cref="ExceptionHandlingMiddleware"/>.</summary>
public static class ExceptionHandlingMiddlewareExtensions
{
    /// <summary>Adds the global JSON exception handler to the pipeline.</summary>
    public static IApplicationBuilder UseGlobalExceptionHandling(this IApplicationBuilder app)
        => app.UseMiddleware<ExceptionHandlingMiddleware>();
}
