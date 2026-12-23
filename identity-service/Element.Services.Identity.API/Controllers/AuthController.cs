using Element.Services.Identity.Core.Application;
using Element.Services.Identity.Core.DTOs;
using Element.Shared.Sessions;
using Microsoft.AspNetCore.Mvc;

namespace Element.Services.Identity.API.Controllers;

/// <summary>
/// Public sign-up and sign-in, and the web session that a sign-in opens (ADR 0009): the browser gets a
/// short-lived access token and a refresh token in two httpOnly cookies, renews them here and signs out here.
/// </summary>
[ApiController]
[Route("api/v1/[controller]")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AuthController(SessionCookies sessionCookies, TimeProvider clock, ILogger<AuthController> logger) : ControllerBase
{
    private const string CaptchaFailedMessage = "Robot olmadığını doğrula (captcha eksik veya geçersiz).";
    private const string InvalidCredentialsMessage = "Invalid credentials.";
    private const string SessionEndedMessage = "Session expired. Sign in again.";

    /// <summary>Creates an account after the captcha check; an address can have one account, a password needs 10 characters.</summary>
    [HttpPost("register")]
    public async Task<IActionResult> Register(
        [FromBody] RegisterRequest request, [FromServices] AccountService accounts, CancellationToken ct)
    {
        switch (await accounts.RegisterAsync(request.Email, request.Password, request.FirstName, request.LastName, request.CaptchaToken, ct))
        {
            case RegistrationOutcome.CaptchaRefused:
                return this.ProblemWithMessage(StatusCodes.Status400BadRequest, CaptchaFailedMessage);

            case RegistrationOutcome.Invalid invalid:
                foreach (var error in invalid.Errors)
                {
                    ModelState.AddModelError(error.Code, error.Description);
                }

                return ValidationProblem(ModelState);

            default:
                return Ok(new { Message = "User registered successfully." });
        }
    }

    /// <summary>
    /// Checks e-mail and password (with lockout) and opens a session: both session cookies are set, and the
    /// access token is also returned in the body for callers that are not a browser. An unknown address is
    /// answered like a wrong password. The gateway additionally limits auth POSTs to 15 per minute per IP.
    /// </summary>
    [HttpPost("login")]
    public async Task<IActionResult> Login(
        [FromBody] LoginRequest request, [FromServices] SignInService signIn, CancellationToken ct)
    {
        switch (await signIn.SignInAsync(request.Email, request.Password, request.CaptchaToken, ct))
        {
            case SignInOutcome.CaptchaRefused:
                return this.ProblemWithMessage(StatusCodes.Status400BadRequest, CaptchaFailedMessage);

            case SignInOutcome.LockedOut:
                return Problem(
                    detail: "Too many failed sign-in attempts. Try again in about 15 minutes.",
                    statusCode: StatusCodes.Status429TooManyRequests);

            case SignInOutcome.SignedIn { Account: var account, Tokens: var tokens }:
                sessionCookies.Write(Response, tokens, clock.GetUtcNow().UtcDateTime);
                return Ok(new AuthResponse(
                    Token: tokens.AccessToken,
                    Email: account.Email,
                    FullName: $"{account.FirstName} {account.LastName}",
                    UserId: tokens.UserId,
                    ExpiresInSeconds: (int)tokens.AccessTokenLifetime.TotalSeconds,
                    SessionExpiresAt: tokens.SessionExpiresAt));

            default:
                return Problem(detail: InvalidCredentialsMessage, statusCode: StatusCodes.Status401Unauthorized);
        }
    }

    /// <summary>
    /// Renews the session from the refresh cookie: a new access cookie and a new refresh cookie, the old
    /// refresh token stops working. 401 (and both cookies removed) when there is no cookie, the session ran
    /// out or ended, or the token had already been replaced: the user signs in again.
    /// </summary>
    [HttpPost("session/refresh")]
    public async Task<IActionResult> RefreshSession([FromServices] SessionService sessions)
    {
        var outcome = await sessions.RenewAsync(Request.Cookies[WebSession.RefreshCookieName]);
        if (outcome is RenewalOutcome.Renewed { Tokens: var tokens })
        {
            sessionCookies.Write(Response, tokens, clock.GetUtcNow().UtcDateTime);
            return Ok(new SessionResponse(
                UserId: tokens.UserId,
                ExpiresInSeconds: (int)tokens.AccessTokenLifetime.TotalSeconds,
                SessionExpiresAt: tokens.SessionExpiresAt));
        }

        if (outcome is RenewalOutcome.ReuseDetected reuse)
        {
            logger.LogWarning(
                "A replaced refresh token of session {SessionId} (account {UserId}) was presented again; the session was ended",
                reuse.SessionId, reuse.UserId);
        }

        sessionCookies.Clear(Response);
        return Problem(detail: SessionEndedMessage, statusCode: StatusCodes.Status401Unauthorized);
    }

    /// <summary>
    /// Signs out: ends the session of the refresh cookie (or of the access token, for a caller without
    /// cookies) and removes both cookies. Always 204, also when there was no session left to end.
    /// </summary>
    [HttpPost("session/logout")]
    public async Task<IActionResult> EndSession([FromServices] SessionService sessions)
    {
        await sessions.SignOutAsync(Request.Cookies[WebSession.RefreshCookieName], User.GetSessionId());
        sessionCookies.Clear(Response);
        return NoContent();
    }
}
