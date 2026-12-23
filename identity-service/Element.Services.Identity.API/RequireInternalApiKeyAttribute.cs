using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace Element.Services.Identity.API;

/// <summary>
/// Closes a controller to everybody but the other services, which send the shared INTERNAL_API_KEY header. Anyone
/// else gets 403, before the rest of the request is looked at. Not 401: the gateway asks here whether a customer's
/// key is good, and 401 is the answer that it is not.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class RequireInternalApiKeyAttribute : Attribute, IAuthorizationFilter
{
    /// <summary>Name of both the request header and the configuration key that hold the shared secret.</summary>
    private const string Name = "INTERNAL_API_KEY";

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var services = context.HttpContext.RequestServices;
        var expected = services.GetRequiredService<IConfiguration>()[Name];
        if (IsExactly(expected, context.HttpContext.Request.Headers[Name].ToString()))
        {
            return;
        }

        var problem = services.GetRequiredService<ProblemDetailsFactory>().CreateProblemDetails(
            context.HttpContext, StatusCodes.Status403Forbidden, detail: $"{Name} required.");
        context.Result = new ObjectResult(problem) { StatusCode = problem.Status };
    }

    /// <summary>Compared in constant time. While no key is configured, nothing matches.</summary>
    private static bool IsExactly(string? expected, string presented) =>
        !string.IsNullOrEmpty(expected)
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(expected));
}
