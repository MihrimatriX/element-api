using Element.Services.Identity.Core.Entities;

namespace Element.Services.Identity.Core.Application;

/// <summary>Writes the account mails; their links open the web app at <paramref name="publicWebOrigin"/>.</summary>
public sealed class AccountMails(string publicWebOrigin)
{
    private readonly string _webApp = publicWebOrigin.TrimEnd('/');

    public AccountMail PasswordReset(string to, string token) => new(
        to,
        "ElementAPI şifre yenileme",
        $"Şifreni yenilemek için bağlantıyı aç:\n{Link("reset-password", to, token)}\n\nBu isteği sen yapmadıysan bağlantıyı kullanma.");

    public AccountMail EmailVerification(string to, string token) => new(
        to,
        "ElementAPI e-posta doğrulama",
        $"Adresini doğrulamak için bağlantıyı aç:\n{Link("verify-email", to, token)}");

    // The token travels in the URL fragment (#), so it never reaches server logs or Referer headers.
    private string Link(string page, string email, string token) =>
        $"{_webApp}/{page}#email={Uri.EscapeDataString(email)}&token={Uri.EscapeDataString(token)}";
}
