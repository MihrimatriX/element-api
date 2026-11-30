using Element.Services.Identity.Infrastructure.Services;
using Element.Shared.Sessions;

namespace Element.Services.Identity.API;

/// <summary>
/// Writes and removes the two cookies of a web session (ADR 0009). Both are <c>HttpOnly</c>, so a script in the
/// page cannot read them, and <c>SameSite=Strict</c>, so another site's request never carries them. They are
/// <c>Secure</c> when the web app is served over https (<c>PUBLIC_WEB_ORIGIN</c>); a local stack on
/// http://localhost works without it.
/// </summary>
public sealed class SessionCookies
{
    private readonly bool _secure;

    /// <summary>Reads <c>PUBLIC_WEB_ORIGIN</c> once: an https origin makes the cookies <c>Secure</c>.</summary>
    public SessionCookies(IConfiguration configuration)
    {
        _secure = (configuration["PUBLIC_WEB_ORIGIN"] ?? string.Empty)
            .TrimStart()
            .StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Sets the access cookie and, when the session got a new refresh token, the refresh cookie. Each cookie
    /// lasts as long as what it carries: the access token's lifetime, and the time left until the session ends.
    /// </summary>
    public void Write(HttpResponse response, SessionTokens tokens, DateTime now)
    {
        response.Cookies.Append(
            WebSession.AccessCookieName,
            tokens.AccessToken,
            Options(WebSession.AccessCookiePath, tokens.AccessTokenLifetime));

        if (tokens.RefreshToken is not null)
        {
            response.Cookies.Append(
                WebSession.RefreshCookieName,
                tokens.RefreshToken,
                Options(WebSession.RefreshCookiePath, tokens.SessionExpiresAt - now));
        }
    }

    /// <summary>Tells the browser to drop both cookies: after signing out, and when a renewal was refused.</summary>
    public void Clear(HttpResponse response)
    {
        response.Cookies.Delete(WebSession.AccessCookieName, Options(WebSession.AccessCookiePath, maxAge: null));
        response.Cookies.Delete(WebSession.RefreshCookieName, Options(WebSession.RefreshCookiePath, maxAge: null));
    }

    private CookieOptions Options(string path, TimeSpan? maxAge) => new()
    {
        HttpOnly = true,
        Secure = _secure,
        SameSite = SameSiteMode.Strict,
        Path = path,
        MaxAge = maxAge,
        IsEssential = true,
    };
}
