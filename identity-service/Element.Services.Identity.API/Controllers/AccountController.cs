using System.ComponentModel.DataAnnotations;
using Element.Services.Identity.Core.Application;
using Element.Services.Identity.Core.Application.Ports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Element.Services.Identity.API.Controllers;

/// <summary>What a user can see and do about their own account: profile, data export and deletion.</summary>
[ApiController]
[Route("api/v1/auth")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AccountController : ControllerBase
{
    private const string ExportScopeNote =
        "Identity and learning data. The simulation wallet, orders and shipments are kept by other services and are not in this file; deleting the account deletes them too.";

    /// <summary>Body of POST delete: the current password and the typed confirmation phrase.</summary>
    public sealed record DeleteRequest([Required, MaxLength(1024)] string Password, [Required, MaxLength(64)] string Confirmation);

    /// <summary>Returns the signed-in user's profile.</summary>
    [Authorize, HttpGet("profile")]
    public async Task<IActionResult> Profile([FromServices] AccountService accounts)
    {
        var account = await accounts.FindAsync(User.RequireUserId());
        return account is null ? Unauthorized() : Ok(ToProfile(account));
    }

    /// <summary>Returns everything this service stores about the caller, without password hash, security stamp or raw API keys.</summary>
    [Authorize, HttpGet("export")]
    public async Task<IActionResult> Export([FromServices] AccountExportService exports)
    {
        var export = await exports.ExportAsync(User.RequireUserId());
        if (export is null)
        {
            return Unauthorized();
        }

        return Ok(new
        {
            exportedAt = export.ExportedAt,
            profile = ToProfile(export.Account),
            learning = export.Achievements,
            apiKeys = export.ApiKeys.Select(key => new { key.Description, key.MaskedKey, key.IsActive, key.CreatedAt }),
            webhooks = export.Webhooks.Select(webhook => new { webhook.Url, webhook.Events }),
            scope = ExportScopeNote,
        });
    }

    /// <summary>
    /// Deletes the account once the confirmation phrase and the password match; keys, webhooks, sessions and
    /// progress go with it, and the deletion is announced to the services that keep the wallet, the orders and
    /// the shipments. Wrong passwords count toward the login lockout (429 once locked).
    /// </summary>
    [Authorize, HttpPost("delete")]
    public async Task<IActionResult> Delete(
        DeleteRequest request, [FromServices] AccountErasureService erasure, [FromServices] SessionCookies sessionCookies)
    {
        switch (await erasure.DeleteAsync(User.RequireUserId(), request.Password, request.Confirmation))
        {
            case DeleteAccountOutcome.AccountGone:
                return Unauthorized();

            case DeleteAccountOutcome.NotConfirmed:
                return this.ProblemWithMessage(StatusCodes.Status400BadRequest, "Şifre veya silme onayı yanlış.");

            case DeleteAccountOutcome.LockedOut:
                return this.TooManyPasswordAttempts();

            case DeleteAccountOutcome.Failed:
                return this.ProblemWithMessage(StatusCodes.Status409Conflict, "Hesap silinemedi. Yeniden deneyebilirsin.");

            default:
                sessionCookies.Clear(Response);
                return Ok(new
                {
                    message = "Hesabın ve öğrenme kayıtların silindi. Oturumların ve API anahtarların kapatıldı. Cüzdan, sipariş ve kargo kayıtların da siliniyor.",
                });
        }
    }

    /// <summary>Tells the web app which optional features (mail recovery, e-mail verification, captcha) this deployment has.</summary>
    [HttpGet("capabilities")]
    public IActionResult Capabilities([FromServices] AccountService accounts)
    {
        var capabilities = accounts.Capabilities();
        return Ok(new
        {
            passwordRecovery = capabilities.Mail,
            emailVerification = capabilities.Mail,
            captcha = capabilities.Captcha,
        });
    }

    private static object ToProfile(Account account) =>
        new { account.Email, account.FirstName, account.LastName, account.EmailConfirmed, account.CreatedAt };
}
