using System.Security.Claims;
using System.Text;
using Element.Gateway.Adapters;
using Element.Gateway.Callers;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Element.Gateway.Tests;

/// <summary>
/// The gateway accepts an access token only when identity-service signed it for this deployment and it has
/// not run out (ADR 0009). Everything else reads as "no session", whatever the reason.
/// </summary>
public class SessionTokenReaderTests
{
    internal const string Secret = "GatewayTestSecretKey_Minimum32Characters!";
    internal static readonly Guid Account = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
    internal static readonly Guid Session = Guid.Parse("11111111-2222-3333-4444-555555555555");

    internal static IConfiguration Config(string? secret = Secret) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["JwtSettings:Secret"] = secret })
        .Build();

    /// <summary>A token like the ones identity-service signs; every part can be bent for a test.</summary>
    internal static string Mint(
        string secret = Secret,
        string? account = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
        string? session = "11111111-2222-3333-4444-555555555555",
        string issuer = "ElementGateway",
        string audience = "ElementMicroservices",
        double validForMinutes = 15,
        string algorithm = SecurityAlgorithms.HmacSha256)
    {
        var claims = new List<Claim>();
        if (account is not null) claims.Add(new Claim("sub", account));
        if (session is not null) claims.Add(new Claim("session_id", session));

        var expires = DateTime.UtcNow.AddMinutes(validForMinutes);
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Subject = new ClaimsIdentity(claims),
            // A token that is already over was issued before it ended, not after.
            NotBefore = expires.AddHours(-1),
            IssuedAt = expires.AddHours(-1),
            Expires = expires,
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret.PadRight(64, '!'))), algorithm),
        });
    }

    private static string MintWithExactKey(string secret) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Issuer = "ElementGateway",
        Audience = "ElementMicroservices",
        Subject = new ClaimsIdentity([new Claim("sub", Account.ToString()), new Claim("session_id", Session.ToString())]),
        Expires = DateTime.UtcNow.AddMinutes(15),
        SigningCredentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)), SecurityAlgorithms.HmacSha256),
    });

    [Fact]
    public async Task ReadAsync_ReturnsAccountAndSession_OfATokenSignedWithTheSharedSecret()
    {
        var reader = new SessionTokenReader(Config());

        var identity = await reader.ReadAsync(MintWithExactKey(Secret));

        identity.Should().Be(new WebSessionIdentity(Account, Session));
    }

    [Fact]
    public async Task ReadAsync_RefusesATokenSignedWithAnotherSecret()
    {
        var reader = new SessionTokenReader(Config());

        (await reader.ReadAsync(MintWithExactKey("SomeOtherSecretKey_AlsoMinimum32Characters"))).Should().BeNull();
    }

    [Fact]
    public async Task ReadAsync_RefusesATokenThatRanOut_AndAllowsForHalfAMinuteOfClockDifference()
    {
        var secret = Secret.PadRight(64, '!');
        var reader = new SessionTokenReader(Config(secret));

        (await reader.ReadAsync(Mint(validForMinutes: -1))).Should().BeNull();
        (await reader.ReadAsync(Mint(validForMinutes: -0.25))).Should().NotBeNull();
        (await reader.ReadAsync(Mint(validForMinutes: 15))).Should().NotBeNull();
    }

    [Theory]
    [InlineData("SomeoneElse", "ElementMicroservices")]
    [InlineData("ElementGateway", "SomeOtherAudience")]
    public async Task ReadAsync_RefusesATokenForAnotherIssuerOrAudience(string issuer, string audience)
    {
        var reader = new SessionTokenReader(Config(Secret.PadRight(64, '!')));

        (await reader.ReadAsync(Mint(issuer: issuer, audience: audience))).Should().BeNull();
    }

    [Theory]
    [InlineData(null, "11111111-2222-3333-4444-555555555555")]
    [InlineData("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", null)]
    [InlineData("not-a-guid", "11111111-2222-3333-4444-555555555555")]
    [InlineData("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", "00000000-0000-0000-0000-000000000000")]
    public async Task ReadAsync_RefusesATokenWithoutAUsableAccountOrSession(string? account, string? session)
    {
        var reader = new SessionTokenReader(Config(Secret.PadRight(64, '!')));

        (await reader.ReadAsync(Mint(account: account, session: session))).Should().BeNull();
    }

    [Fact]
    public async Task ReadAsync_RefusesAnotherSigningAlgorithm_EvenWithTheRightKey()
    {
        var reader = new SessionTokenReader(Config(Secret.PadRight(64, '!')));

        (await reader.ReadAsync(Mint(algorithm: SecurityAlgorithms.HmacSha512))).Should().BeNull();
    }

    [Fact]
    public async Task ReadAsync_RefusesAnUnsignedToken()
    {
        var reader = new SessionTokenReader(Config());
        var unsigned = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "ElementGateway",
            Audience = "ElementMicroservices",
            Subject = new ClaimsIdentity([new Claim("sub", Account.ToString()), new Claim("session_id", Session.ToString())]),
            Expires = DateTime.UtcNow.AddMinutes(15),
        });

        unsigned.Should().EndWith(".");
        (await reader.ReadAsync(unsigned)).Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not.a.token")]
    [InlineData("ele_live_12345678901234567890123456789012")]
    public async Task ReadAsync_RefusesWhatIsNotAToken(string? value)
    {
        var reader = new SessionTokenReader(Config());

        (await reader.ReadAsync(value)).Should().BeNull();
        (await reader.ReadAsync(new string('a', 5000))).Should().BeNull();
    }

    [Fact]
    public async Task ReadAsync_AcceptsNothing_WhenNoSecretIsConfigured()
    {
        var reader = new SessionTokenReader(new ConfigurationBuilder().Build());

        (await reader.ReadAsync(MintWithExactKey(Secret))).Should().BeNull();
    }
}
