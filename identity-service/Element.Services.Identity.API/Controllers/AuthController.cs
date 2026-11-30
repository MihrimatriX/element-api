using Element.Services.Identity.Core.DTOs;
using Element.Services.Identity.Core.Entities;
using Element.Services.Identity.Infrastructure.Services;
using Element.Shared.Sessions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace Element.Services.Identity.API.Controllers;

/// <summary>
/// Public sign-up and sign-in, and the web session that a sign-in opens (ADR 0009): the browser gets a
/// short-lived access token and a refresh token in two httpOnly cookies, renews them here and signs out here.
/// </summary>
[ApiController]
[Route("api/v1/[controller]")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AuthController(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    SessionService sessions,
    SessionCookies sessionCookies,
    TimeProvider clock,
    ICaptchaVerifier captchaVerifier) : ControllerBase
{
    private const string CaptchaFailedMessage = "Robot olmadığını doğrula (captcha eksik veya geçersiz).";
    private const string InvalidCredentialsMessage = "Invalid credentials.";
    private const string SessionEndedMessage = "Session expired. Sign in again.";

    /// <summary>Creates an account after the captcha check; Identity enforces unique e-mail and password length.</summary>
    [HttpPost("register")]
    public async Task<IActionResult> Register([FromBody] RegisterRequest request, CancellationToken ct)
    {
        if (!await captchaVerifier.VerifyAsync(request.CaptchaToken, ct))
        {
            return this.ProblemWithMessage(StatusCodes.Status400BadRequest, CaptchaFailedMessage);
        }

        var user = new ApplicationUser
        {
            UserName = request.Email,
            Email = request.Email,
            FirstName = request.FirstName,
            LastName = request.LastName,
        };

        var result = await userManager.CreateAsync(user, request.Password);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
            {
                ModelState.AddModelError(error.Code, error.Description);
            }

            return ValidationProblem(ModelState);
        }

        return Ok(new { Message = "User registered successfully." });
    }

    /// <summary>
    /// Checks e-mail and password (with lockout) and opens a session: both session cookies are set, and the
    /// access token is also returned in the body for callers that are not a browser.
    /// </summary>
    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken ct)
    {
        if (!await captchaVerifier.VerifyAsync(request.CaptchaToken, ct))
        {
            return this.ProblemWithMessage(StatusCodes.Status400BadRequest, CaptchaFailedMessage);
        }

        var user = await userManager.FindByEmailAsync(request.Email);
        if (user is null)
        {
            return Problem(detail: InvalidCredentialsMessage, statusCode: StatusCodes.Status401Unauthorized);
        }

        // Five failed attempts lock the account for 15 minutes (Identity options in Program.cs).
        // The gateway additionally limits auth POSTs to 15 per minute per IP.
        var signInResult = await signInManager.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
        if (signInResult.IsLockedOut)
        {
            return Problem(
                detail: "Too many failed sign-in attempts. Try again in about 15 minutes.",
                statusCode: StatusCodes.Status429TooManyRequests);
        }

        if (!signInResult.Succeeded)
        {
            return Problem(detail: InvalidCredentialsMessage, statusCode: StatusCodes.Status401Unauthorized);
        }

        var tokens = await sessions.StartAsync(user);
        sessionCookies.Write(Response, tokens, clock.GetUtcNow().UtcDateTime);
        return Ok(new AuthResponse(
            Token: tokens.AccessToken,
            Email: user.Email ?? string.Empty,
            FullName: $"{user.FirstName} {user.LastName}",
            UserId: tokens.UserId,
            ExpiresInSeconds: (int)tokens.AccessTokenLifetime.TotalSeconds,
            SessionExpiresAt: tokens.SessionExpiresAt));
    }

    /// <summary>
    /// Renews the session from the refresh cookie: a new access cookie and a new refresh cookie, the old
    /// refresh token stops working. 401 (and both cookies removed) when there is no cookie, the session ran
    /// out or ended, or the token had already been replaced: the user signs in again.
    /// </summary>
    [HttpPost("session/refresh")]
    public async Task<IActionResult> RefreshSession()
    {
        Request.Cookies.TryGetValue(WebSession.RefreshCookieName, out var refreshToken);
        var tokens = await sessions.RenewAsync(refreshToken);
        if (tokens is null)
        {
            sessionCookies.Clear(Response);
            return Problem(detail: SessionEndedMessage, statusCode: StatusCodes.Status401Unauthorized);
        }

        sessionCookies.Write(Response, tokens, clock.GetUtcNow().UtcDateTime);
        return Ok(new SessionResponse(
            UserId: tokens.UserId,
            ExpiresInSeconds: (int)tokens.AccessTokenLifetime.TotalSeconds,
            SessionExpiresAt: tokens.SessionExpiresAt));
    }

    /// <summary>
    /// Signs out: ends the session of the refresh cookie (or of the access token, for a caller without
    /// cookies) and removes both cookies. Always 204, also when there was no session left to end.
    /// </summary>
    [HttpPost("session/logout")]
    public async Task<IActionResult> EndSession()
    {
        Request.Cookies.TryGetValue(WebSession.RefreshCookieName, out var refreshToken);
        await sessions.EndAsync(refreshToken, User.GetSessionId());
        sessionCookies.Clear(Response);
        return NoContent();
    }
}
