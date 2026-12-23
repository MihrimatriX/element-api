using Element.Services.Identity.Core.Application;
using Microsoft.AspNetCore.Authentication.JwtBearer;

namespace Element.Services.Identity.API;

/// <summary>
/// The part of checking an access token that its signature cannot answer: whether the account, its password and
/// the session are still the ones it was issued for (<see cref="SessionService.AcceptsAsync"/>).
/// </summary>
internal static class AccessTokenGuard
{
    /// <summary>Fails the authentication of a validly signed token whose session is over or whose password changed.</summary>
    public static async Task RejectTokenOfStaleOrEndedSessionAsync(TokenValidatedContext context)
    {
        var sessions = context.HttpContext.RequestServices.GetRequiredService<SessionService>();
        var token = context.Principal;
        if (token?.GetUserId() is not { } userId
            || token.GetSessionId() is not { } sessionId
            || !await sessions.AcceptsAsync(userId, token.GetSecurityStamp(), sessionId))
        {
            context.Fail("Session expired. Sign in again.");
        }
    }
}
