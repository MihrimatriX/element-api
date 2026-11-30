using System.Text;
using Element.Shared.Sessions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Element.Gateway.Middleware.Sessions;

/// <summary>Who a valid access token names: the account and the web session it was issued for.</summary>
public readonly record struct WebSessionIdentity(Guid UserId, Guid SessionId);

/// <summary>
/// Checks the access token of a web session (ADR 0009) without asking identity-service: the signature
/// (HMAC-SHA256 with <c>JwtSettings:Secret</c>, the value identity-service signs with), the issuer, the
/// audience and the lifetime. Whether the session was ended early is a separate question that the caller
/// answers from Redis.
/// </summary>
public sealed class SessionTokenReader
{
    // A real token is about 500 characters; nothing longer is worth the signature check.
    private const int MaxTokenLength = 4096;

    private readonly JsonWebTokenHandler _handler = new() { MapInboundClaims = false };
    private readonly TokenValidationParameters? _validation;

    /// <summary>
    /// Reads the JWT settings once. Without a secret no token is accepted; Program.cs refuses to start in
    /// that state, so only a test that does not care about sessions runs without one.
    /// </summary>
    public SessionTokenReader(IConfiguration configuration)
    {
        var secret = configuration["JwtSettings:Secret"];
        if (string.IsNullOrWhiteSpace(secret))
        {
            return;
        }

        _validation = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = configuration["JwtSettings:Issuer"] ?? WebSession.DefaultIssuer,
            ValidAudience = configuration["JwtSettings:Audience"] ?? WebSession.DefaultAudience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)),
            // Only the algorithm identity-service signs with: a token that names another one is refused.
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ClockSkew = WebSession.ClockSkew,
        };
    }

    /// <summary>
    /// Returns the account and session of a token that passes every check, or null for anything else: no
    /// token, a forged or expired one, or one without a usable account or session id.
    /// </summary>
    public async Task<WebSessionIdentity?> ReadAsync(string? token)
    {
        if (_validation is null || string.IsNullOrEmpty(token) || token.Length > MaxTokenLength)
        {
            return null;
        }

        var result = await _handler.ValidateTokenAsync(token, _validation);
        if (!result.IsValid
            || !TryReadGuid(result.Claims, JwtRegisteredClaimNames.Sub, out var userId)
            || !TryReadGuid(result.Claims, WebSession.SessionIdClaim, out var sessionId))
        {
            return null;
        }

        return new WebSessionIdentity(userId, sessionId);
    }

    private static bool TryReadGuid(IDictionary<string, object> claims, string name, out Guid value)
    {
        value = Guid.Empty;
        return claims.TryGetValue(name, out var raw)
            && Guid.TryParse(raw?.ToString(), out value)
            && value != Guid.Empty;
    }
}
