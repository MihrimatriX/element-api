using Microsoft.AspNetCore.Routing.Template;

namespace Element.Science.Http;

/// <summary>Answers requests that no endpoint took. A fallback accepts every method, so it also gets a POST to an address that only reads.</summary>
public static class UnmatchedRequest
{
    /// <summary>405 with the methods an address does have, 404 when there is no such address.</summary>
    public static IResult Answer(HttpContext context, EndpointDataSource endpoints)
    {
        var methods = endpoints.Endpoints.OfType<RouteEndpoint>()
            // Fallbacks come last and match every path; they are not addresses of their own.
            .Where(endpoint => endpoint.Order != int.MaxValue && Matches(endpoint, context.Request.Path))
            .SelectMany(endpoint => endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
            .Distinct()
            .Order()
            .ToArray();
        if (methods.Length == 0)
        {
            return Problem(context, StatusCodes.Status404NotFound,
                "Endpoint not available in the scientific profile", "GET /api/v2 lists every endpoint.");
        }

        context.Response.Headers.Allow = string.Join(", ", methods);
        return Problem(context, StatusCodes.Status405MethodNotAllowed,
            "Method not allowed", $"This API is read-only. Use {string.Join(" or ", methods)}.");
    }

    private static bool Matches(RouteEndpoint endpoint, PathString path) =>
        new TemplateMatcher(new RouteTemplate(endpoint.RoutePattern), []).TryMatch(path, []);

    private static IResult Problem(HttpContext context, int status, string title, string detail) =>
        Results.Problem(statusCode: status, title: title, detail: detail, instance: context.Request.Path.Value);
}
