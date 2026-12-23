using System.ComponentModel.DataAnnotations;
using Element.Services.Identity.Core.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Element.Services.Identity.API.Controllers;

/// <summary>A new password: with the current one, or through a link sent by e-mail.</summary>
[ApiController]
[Route("api/v1/auth/password")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PasswordController(PasswordService passwords) : ControllerBase
{
    // Request bounds match RegisterRequest/LoginRequest (email 254, password 1024).

    /// <summary>Body of POST password/forgot.</summary>
    public sealed record EmailRequest([Required, EmailAddress, MaxLength(254)] string Email);

    /// <summary>Body of POST password/reset: the address, the token from the reset link and the new password.</summary>
    public sealed record ResetRequest(
        [Required, EmailAddress, MaxLength(254)] string Email,
        [Required, MaxLength(2048)] string Token,
        [Required, MinLength(10), MaxLength(1024)] string Password);

    /// <summary>Body of POST password/change.</summary>
    public sealed record ChangeRequest(
        [Required, MaxLength(1024)] string CurrentPassword,
        [Required, MinLength(10), MaxLength(1024)] string Password);

    /// <summary>
    /// E-mails a password reset link (at most once per account per 2 minutes); the answer is the same
    /// whether or not the address has an account.
    /// </summary>
    [HttpPost("forgot")]
    public async Task<IActionResult> Forgot(EmailRequest request)
    {
        var outcome = await passwords.SendResetLinkAsync(request.Email);
        return outcome is MailRequestOutcome.MailNotConfigured
            ? this.ProblemWithMessage(
                StatusCodes.Status503ServiceUnavailable,
                "E-postasız beta: e-posta ile şifre kurtarma henüz yapılandırılmadı.")
            : Accepted(new { message = "Bu adresle bir hesap varsa şifre yenileme bağlantısı gönderildi." });
    }

    /// <summary>
    /// Sets a new password from a reset link, clears any lockout, ends every session, deactivates all API keys
    /// and deletes all webhooks of the account. An unknown address is answered like a bad link.
    /// </summary>
    [HttpPost("reset")]
    public async Task<IActionResult> Reset(ResetRequest request)
    {
        var outcome = await passwords.ResetAsync(request.Email, request.Token, request.Password);
        return outcome is NewPasswordOutcome.Changed
            ? Ok(new { message = "Şifren yenilendi. Yeniden giriş yapabilirsin; API anahtarların kapatıldı, webhook'ların silindi." })
            : this.ProblemWithMessage(
                StatusCodes.Status400BadRequest, "Bağlantı geçersiz, süresi dolmuş veya şifre koşulları sağlanmıyor.");
    }

    /// <summary>
    /// Changes the password of the signed-in user; old sessions, all API keys and all webhooks stop working.
    /// Wrong current passwords count toward the login lockout (429 once locked).
    /// </summary>
    [Authorize, HttpPost("change")]
    public async Task<IActionResult> Change(ChangeRequest request, [FromServices] SessionCookies sessionCookies)
    {
        switch (await passwords.ChangeAsync(User.RequireUserId(), request.CurrentPassword, request.Password))
        {
            case NewPasswordOutcome.Changed:
                sessionCookies.Clear(Response);
                return Ok(new { message = "Şifren değişti. Tüm cihazlarda yeniden giriş yapmalısın; API anahtarların kapatıldı, webhook'ların silindi." });

            case NewPasswordOutcome.AccountGone:
                return Unauthorized();

            case NewPasswordOutcome.LockedOut:
                return this.TooManyPasswordAttempts();

            default:
                return this.ProblemWithMessage(
                    StatusCodes.Status400BadRequest, "Mevcut şifre yanlış veya yeni şifre koşulları sağlanmıyor.");
        }
    }
}
