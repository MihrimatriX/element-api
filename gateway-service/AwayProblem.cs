using Element.Shared.Http;
using Microsoft.AspNetCore.WebUtilities;
using Yarp.ReverseProxy.Transforms;

namespace Element.Gateway;

/// <summary>The answers for a request that could not be served: which part did not answer is ours to know, when to try again is the caller's.</summary>
public static class AwayProblem
{
    /// <summary>A stopped service is back in seconds when it was restarted, and a caller that waits this long is not a burden.</summary>
    private const string RetryAfterSeconds = "5";

    /// <summary>Writes a 502, 503 or 504 that tells the caller when to come back.</summary>
    public static Task WriteAsync(HttpContext context, int status, string detail)
    {
        context.Response.Headers.RetryAfter = RetryAfterSeconds;
        return ProblemResponse.WriteAsync(context, status, ReasonPhrases.GetReasonPhrase(status), detail);
    }

    /// <summary>
    /// Takes the "Content-Length: 0" off an error that a service did not explain. It is a promise to send nothing,
    /// and StatusCodePages keeps it: <see cref="WriteMissingBodyAsync"/> would never be asked.
    /// </summary>
    public static ValueTask LeaveRoomForAMissingBodyAsync(ResponseTransformContext context)
    {
        if (context.ProxyResponse is { IsSuccessStatusCode: false, Content.Headers.ContentLength: 0 })
            context.HttpContext.Response.ContentLength = null;
        return ValueTask.CompletedTask;
    }

    /// <summary>Gives an error that has no body yet the one a caller can read. An answer that a service wrote itself never gets here.</summary>
    public static Task WriteMissingBodyAsync(HttpContext context)
    {
        var status = context.Response.StatusCode;
        var isAway = status is StatusCodes.Status502BadGateway or StatusCodes.Status504GatewayTimeout;
        if (context.Request.Path.StartsWithSegments("/api/v2"))
            return WriteScienceAsync(context, status, isAway);

        const string DidNotAnswer = "This part of the API did not answer. Try again in a few seconds.";
        return isAway
            ? WriteAsync(context, status, DidNotAnswer)
            : ProblemResponse.WriteAsync(context, status, ReasonPhrases.GetReasonPhrase(status), Explain(context.Request, status));
    }

    private static string Explain(HttpRequest request, int status) => status switch
    {
        // Only identity's session addresses answer an empty 401; a wrong API key is refused with words of its own.
        StatusCodes.Status401Unauthorized => "Sign in first. This address works with a session, not with an API key.",
        StatusCodes.Status404NotFound => "There is nothing at this address.",
        StatusCodes.Status405MethodNotAllowed => $"{request.Method} is not possible here. The Allow header lists what is.",
        _ => "The request was refused.",
    };

    /// <summary>
    /// The one problem that ProblemResponse does not write: its "type" is part of the published v2 contract
    /// (openapi.json), where science-service uses the RFC 9110 links of Results.Problem.
    /// </summary>
    private static Task WriteScienceAsync(HttpContext context, int status, bool isAway)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (isAway)
            context.Response.Headers.RetryAfter = RetryAfterSeconds;
        return Results.Problem(
            statusCode: status,
            detail: status == StatusCodes.Status405MethodNotAllowed
                ? "The scientific API is read-only. Use GET or HEAD."
                : "The scientific API did not answer. Try again in a few seconds.",
            instance: context.Request.Path.Value).ExecuteAsync(context);
    }
}
