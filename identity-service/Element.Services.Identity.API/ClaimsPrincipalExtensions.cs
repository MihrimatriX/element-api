using System.Security.Claims;
using Element.Services.Identity.Infrastructure.Services;
using Element.Shared.Sessions;

namespace Element.Services.Identity.API;

/// <summary>Reads the signed-in account and its session from the JWT so every controller identifies the caller the same way.</summary>
internal static class ClaimsPrincipalExtensions
{
    /// <summary>
    /// Returns the user id, or null when the claim is missing or not a Guid. ASP.NET maps the JWT "sub" claim to
    /// NameIdentifier; "sub" itself is the fallback.
    /// </summary>
    public static Guid? GetUserId(this ClaimsPrincipal user)
    {
        var value = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");
        return Guid.TryParse(value, out var userId) ? userId : null;
    }

    /// <summary>
    /// The user id behind <c>[Authorize]</c>. <see cref="AccessTokenGuard"/> lets no token through without one,
    /// so this only throws when it is called from an endpoint that is open to everyone.
    /// </summary>
    public static Guid RequireUserId(this ClaimsPrincipal user) =>
        user.GetUserId() ?? throw new InvalidOperationException("The caller is not signed in.");

    /// <summary>Returns the id of the web session the access token belongs to, or null when the caller is not signed in.</summary>
    public static Guid? GetSessionId(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(WebSession.SessionIdClaim), out var sessionId) ? sessionId : null;

    /// <summary>Returns the security stamp the access token was issued under; it is out of date once the password changed.</summary>
    public static string? GetSecurityStamp(this ClaimsPrincipal user) => user.FindFirstValue(TokenService.SecurityStampClaimType);
}
