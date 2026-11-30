using Microsoft.AspNetCore.Mvc;

namespace Element.Services.Identity.API;

/// <summary>Error answers in the one shape every service uses: RFC 9457 <c>application/problem+json</c>.</summary>
internal static class ProblemResults
{
    /// <summary>
    /// Builds a problem+json answer whose <c>detail</c> is <paramref name="message"/>.
    /// The sentence is repeated in <c>message</c>, the only member these endpoints sent before,
    /// so a client written against the old body keeps working.
    /// </summary>
    public static ObjectResult ProblemWithMessage(this ControllerBase controller, int statusCode, string message)
    {
        return controller.Problem(
            detail: message,
            statusCode: statusCode,
            extensions: new Dictionary<string, object?> { ["message"] = message });
    }
}
