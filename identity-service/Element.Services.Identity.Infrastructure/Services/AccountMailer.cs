using System.Net;
using System.Net.Mail;
using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Core.Entities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Element.Services.Identity.Infrastructure.Services;

/// <summary>SMTP implementation of <see cref="IAccountMailer"/>, configured through the <c>Mail:*</c> settings.</summary>
public sealed class AccountMailer(IConfiguration configuration, ILogger<AccountMailer> logger) : IAccountMailer
{
    private const int DefaultSmtpPort = 587;
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(10);

    /// <inheritdoc />
    public bool Enabled =>
        !string.IsNullOrWhiteSpace(configuration["Mail:Host"])
        && !string.IsNullOrWhiteSpace(configuration["Mail:From"]);

    /// <inheritdoc />
    public async Task<bool> SendAsync(AccountMail mail, CancellationToken ct)
    {
        if (!Enabled)
        {
            throw new InvalidOperationException("Account email is not configured.");
        }

        var smtpPort = configuration.GetValue("Mail:Port", DefaultSmtpPort);
        using var smtpClient = new SmtpClient(configuration["Mail:Host"], smtpPort)
        {
            EnableSsl = configuration.GetValue("Mail:EnableSsl", true),
            Credentials = new NetworkCredential(configuration["Mail:Username"], configuration["Mail:Password"]),
        };

        using var mailMessage = new MailMessage(configuration["Mail:From"]!, mail.To, mail.Subject, mail.Body);
        // SmtpClient.Timeout only applies to synchronous Send; bound the async send explicitly.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(SendTimeout);
        try
        {
            await smtpClient.SendMailAsync(mailMessage, timeout.Token);
            return true;
        }
        catch (SmtpException refusal)
        {
            // Servers repeat the address in the reason they give ("550 no such user <…>"), so the exception stays out
            // of the log. What is left is the kind of refusal and, without an answer, the kind of failure.
            logger.LogWarning(
                "{Mail} was not taken by the SMTP server: {Status} ({Failure})",
                mail, refusal.StatusCode, (refusal.InnerException ?? refusal).GetType().Name);
            return false;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("{Mail} was not taken by the SMTP server within {Seconds} s", mail, SendTimeout.TotalSeconds);
            return false;
        }
    }

    /// <inheritdoc />
    public void SendInBackground(AccountMail mail) => _ = SendOrLogAsync(mail);

    private async Task SendOrLogAsync(AccountMail mail)
    {
        // SmtpClient resolves and connects before its first await; the caller must not wait for that either.
        await Task.Yield();
        try
        {
            await SendAsync(mail, CancellationToken.None);
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "{Mail} failed", mail);
        }
    }
}
