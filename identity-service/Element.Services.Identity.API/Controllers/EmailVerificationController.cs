using System.ComponentModel.DataAnnotations;
using Element.Services.Identity.Core.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Element.Services.Identity.API.Controllers;

/// <summary>Verifies the e-mail address of an account through a link sent to it.</summary>
[ApiController]
[Route("api/v1/auth/email")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class EmailVerificationController(EmailVerificationService verification) : ControllerBase
{
    /// <summary>Body of POST email/verify: the address and the token from the verification link.</summary>
    public sealed record VerifyRequest([Required, EmailAddress, MaxLength(254)] string Email, [Required, MaxLength(2048)] string Token);

    /// <summary>
    /// E-mails an address verification link to the signed-in user (nothing is sent when already verified,
    /// or when a verification mail already went out in the last 2 minutes).
    /// </summary>
    [Authorize, HttpPost("send-verification")]
    public async Task<IActionResult> SendVerification(CancellationToken ct) =>
        await verification.SendLinkAsync(User.RequireUserId(), ct) switch
        {
            MailRequestOutcome.MailNotConfigured => this.ProblemWithMessage(
                StatusCodes.Status503ServiceUnavailable, "E-posta doğrulama bu kurulumda yapılandırılmadı."),
            MailRequestOutcome.MailNotTaken => this.ProblemWithMessage(
                StatusCodes.Status503ServiceUnavailable, "E-posta şu an gönderilemedi. Birkaç dakika sonra yeniden dene."),
            MailRequestOutcome.AccountGone => Unauthorized(),
            _ => Accepted(new { message = "Doğrulama bağlantısı e-posta adresine gönderildi." }),
        };

    /// <summary>Marks the e-mail address as verified using the token from the verification link.</summary>
    [HttpPost("verify")]
    public async Task<IActionResult> Verify(VerifyRequest request) =>
        await verification.VerifyAsync(request.Email, request.Token)
            ? Ok(new { message = "E-posta adresin doğrulandı." })
            : this.ProblemWithMessage(StatusCodes.Status400BadRequest, "Doğrulama bağlantısı geçersiz veya süresi dolmuş.");
}
