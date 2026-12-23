using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Element.Services.Identity.Core.Application.Ports;
using Element.Shared.Sessions;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;

namespace Element.Services.Identity.Infrastructure.Services;

/// <summary>
/// Creates the signed access token (a JWT) of a session. The API project and the gateway validate incoming
/// tokens with the same JwtSettings.
/// </summary>
public class TokenService : IAccessTokens
{
    /// <summary>Claim that carries the user's security stamp; a token whose stamp is out of date is rejected.</summary>
    public const string SecurityStampClaimType = "security_stamp";

    /// <summary>Issuer used when JwtSettings:Issuer is not configured.</summary>
    public const string DefaultIssuer = WebSession.DefaultIssuer;

    /// <summary>Audience used when JwtSettings:Audience is not configured.</summary>
    public const string DefaultAudience = WebSession.DefaultAudience;

    /// <summary>
    /// Minutes an access token lives when JwtSettings:ExpiryMinutes is not configured. Short on purpose: the
    /// session is renewed with the refresh token, and a token that leaks is useless a quarter of an hour later.
    /// </summary>
    public const double DefaultExpiryMinutes = 15;

    private readonly IConfiguration _configuration;
    private readonly TimeProvider _clock;

    /// <summary>Creates the service; JWT settings are read on every call so configuration changes apply immediately.</summary>
    public TokenService(IConfiguration configuration, TimeProvider clock)
    {
        _configuration = configuration;
        _clock = clock;
    }

    /// <summary>How long an access token is valid (JwtSettings:ExpiryMinutes).</summary>
    public TimeSpan Lifetime => ReadAccessTokenLifetime(_configuration);

    /// <summary>Reads JwtSettings:ExpiryMinutes; whoever needs the lifetime without a token service uses this.</summary>
    public static TimeSpan ReadAccessTokenLifetime(IConfiguration configuration)
    {
        var configured = configuration["JwtSettings:ExpiryMinutes"];
        var minutes = configured is null
            ? DefaultExpiryMinutes
            : double.Parse(configured, CultureInfo.InvariantCulture);
        return TimeSpan.FromMinutes(minutes);
    }

    /// <summary>
    /// Builds an HMAC-SHA256 signed JWT with the user's id, e-mail, names and security stamp, and the id of
    /// the session it belongs to. It stops working when it runs out, when the password changes (the stamp)
    /// and when the session ends.
    /// </summary>
    public string Issue(Account account, Guid sessionId)
    {
        var secretKey = _configuration["JwtSettings:Secret"]
            ?? throw new InvalidOperationException("JWT Secret key not configured.");
        var issuer = _configuration["JwtSettings:Issuer"] ?? DefaultIssuer;
        var audience = _configuration["JwtSettings:Audience"] ?? DefaultAudience;

        var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secretKey));
        var signingCredentials = new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, account.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, account.Email),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new(SecurityStampClaimType, account.SecurityStamp ?? string.Empty),
            new(WebSession.SessionIdClaim, sessionId.ToString("D")),
            new("firstName", account.FirstName),
            new("lastName", account.LastName),
        };

        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: claims,
            expires: _clock.GetUtcNow().UtcDateTime.Add(Lifetime),
            signingCredentials: signingCredentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
