using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Element.Shared.Http;

/// <summary>
/// The one writer of errors that no controller produced (middleware, limiter, exception handler): an RFC 9457
/// problem in the API's shape, camelCase with the request path as instance, that no cache may keep.
/// </summary>
public static class ProblemResponse
{
    /// <summary>Media type of a problem body.</summary>
    public const string ContentType = "application/problem+json";

    private const string NoStore = "no-store";

    /// <summary>
    /// Sets the status and writes the body. A stricter Cache-Control that is already there ("private, no-store")
    /// stays; anything that would let a cache keep the error is replaced.
    /// </summary>
    public static Task WriteAsync(
        HttpContext context, int status, string title, string detail, CancellationToken cancellationToken = default)
    {
        var response = context.Response;
        response.StatusCode = status;
        response.ContentType = ContentType;
        if (!response.Headers.CacheControl.ToString().Contains(NoStore, StringComparison.OrdinalIgnoreCase))
            response.Headers.CacheControl = NoStore;

        var problem = new
        {
            Type = $"https://httpstatuses.com/{status}",
            Title = title,
            Status = status,
            Detail = detail,
            Instance = context.Request.Path.Value,
        };
        return response.WriteAsync(JsonSerializer.Serialize(problem, JsonSerializerOptions.Web), cancellationToken);
    }
}
