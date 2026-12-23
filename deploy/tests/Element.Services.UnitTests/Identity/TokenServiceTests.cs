using System.IdentityModel.Tokens.Jwt;
using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Configuration;

namespace Element.Services.UnitTests.Identity;

public class TokenServiceTests
{
    [Fact]
    public void Issue_NamesTheAccountItsStampAndTheSession_AndRunsOutOnTime()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["JwtSettings:Secret"] = "SuperSecretKeyForTestingPurposesOnly123!",
                ["JwtSettings:Issuer"] = "ElementTest",
                ["JwtSettings:Audience"] = "ElementTestAudience",
                ["JwtSettings:ExpiryMinutes"] = "60"
            })
            .Build();

        var account = new Account(
            Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"), "test@element.dev", "Ada", "Lovelace",
            EmailConfirmed: false, CreatedAt: IdentityWorld.Start, SecurityStamp: "stamp-7");

        var sessionId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var service = new TokenService(config, new IdentityWorld.ManualClock(IdentityWorld.Start));
        var token = service.Issue(account, sessionId);

        token.Should().NotBeNullOrWhiteSpace();

        var handler = new JwtSecurityTokenHandler();
        var jwt = handler.ReadJwtToken(token);

        jwt.Issuer.Should().Be("ElementTest");
        jwt.Audiences.Should().Contain("ElementTestAudience");
        jwt.Claims.Should().Contain(c => c.Type == JwtRegisteredClaimNames.Sub && c.Value == account.Id.ToString());
        jwt.Claims.Should().Contain(c => c.Type == JwtRegisteredClaimNames.Email && c.Value == account.Email);
        jwt.Claims.Should().Contain(c => c.Type == "firstName" && c.Value == "Ada");
        jwt.Claims.Should().Contain(c => c.Type == "security_stamp" && c.Value == "stamp-7");
        // The gateway and identity-service both look the session up by this claim.
        jwt.Claims.Should().Contain(c => c.Type == "session_id" && c.Value == "11111111-2222-3333-4444-555555555555");
        jwt.ValidTo.Should().Be(IdentityWorld.Start.AddMinutes(60));
    }

    [Fact]
    public void Lifetime_IsAQuarterOfAnHour_WhenNothingIsConfigured()
    {
        var service = new TokenService(new ConfigurationBuilder().Build(), TimeProvider.System);

        service.Lifetime.Should().Be(TimeSpan.FromMinutes(15));
    }

    [Fact]
    public void Lifetime_ReadsFractionsOfAMinute_WhateverTheServerCulture()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["JwtSettings:ExpiryMinutes"] = "0.5" })
            .Build();
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            // Turkish writes a half as "0,5"; the setting is not a sentence in anyone's language.
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("tr-TR");

            new TokenService(config, TimeProvider.System).Lifetime.Should().Be(TimeSpan.FromSeconds(30));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }
}
