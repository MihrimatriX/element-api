using System.Security.Cryptography;
using System.Text;
using Element.Gateway.Callers;
using FluentAssertions;

namespace Element.Gateway.Tests;

/// <summary>The values the caller checks are made of are valid by construction.</summary>
public class ApiKeyTests
{
    internal const string Valid = "ele_live_12345678901234567890123456789012";

    [Fact]
    public void Parse_KeepsTheKey_AndKnowsItsHash()
    {
        var key = ApiKey.Parse(Valid)!;

        key.Raw.Should().Be(Valid);
        // The hash identity-service stores and marks as revoked: SHA-256, lowercase hex.
        key.Hash.Should().Be(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Valid))).ToLowerInvariant());
        key.Should().Be(ApiKey.Parse(Valid));
    }

    [Theory]
    [InlineData("invalid_format_key")]
    [InlineData("ele_live_")]
    [InlineData("ele_live_1234567890123456789012345678901")]   // one too short
    [InlineData("ele_live_123456789012345678901234567890123")] // one too long
    [InlineData("ELE_LIVE_12345678901234567890123456789012")]
    [InlineData("ele_test_12345678901234567890123456789012")]
    [InlineData(" ele_live_1234567890123456789012345678901")]
    public void Parse_RefusesWhatDoesNotHaveTheForm(string presented) => ApiKey.Parse(presented).Should().BeNull();

    [Fact]
    public void AKey_DoesNotPrintItself()
    {
        var key = ApiKey.Parse(Valid)!;

        $"{key}".Should().NotContain("1234").And.NotContain(key.Hash);
    }

    [Fact]
    public void AnOwner_HasAnAccountAndAQuota()
    {
        FluentActions.Invoking(() => new ApiKeyOwner(Guid.Empty, 10)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => new ApiKeyOwner(Guid.NewGuid(), 0)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => new ApiKeyOwner(Guid.NewGuid(), -1)).Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(1, 9, false)]
    [InlineData(10, 0, false)]
    [InlineData(11, 0, true)]
    [InlineData(500, 0, true)]
    public void AQuotaOfTen_EndsWithTheTenthRequest(long used, long remaining, bool exceeded)
    {
        var usage = new QuotaUsage(10, used);

        usage.Remaining.Should().Be(remaining);
        usage.IsExceeded.Should().Be(exceeded);
    }
}
