using Element.Shared.ApiKeys;
using FluentAssertions;

namespace Element.Services.UnitTests.Shared;

/// <summary>The Redis entry the gateway and identity-service both read: what is written can be read back, and nothing else passes for it.</summary>
public class ApiKeyCacheEntryTests
{
    [Fact]
    public void ActiveEntry_ReadsBackTheOwnerAndTheRateLimit()
    {
        var userId = Guid.NewGuid();

        ApiKeyCacheEntry.TryReadActive(ApiKeyCacheEntry.Active(userId, 7), out var readUserId, out var readRateLimit)
            .Should().BeTrue();

        readUserId.Should().Be(userId);
        readRateLimit.Should().Be(7);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(ApiKeyCacheEntry.Revoked)]
    [InlineData("active:")]
    [InlineData("active:3f2c1d9e-8f5b-4c1a-9a57-0d6f0b1c2e11")]
    [InlineData("active:3f2c1d9e-8f5b-4c1a-9a57-0d6f0b1c2e11:")]
    [InlineData("active:3f2c1d9e-8f5b-4c1a-9a57-0d6f0b1c2e11:-5")]
    [InlineData("active:3f2c1d9e-8f5b-4c1a-9a57-0d6f0b1c2e11:10:extra")]
    [InlineData("active:3f2c1d9e8f5b4c1a9a570d6f0b1c2e11:10")]
    [InlineData("ACTIVE:3f2c1d9e-8f5b-4c1a-9a57-0d6f0b1c2e11:10")]
    public void AnythingElse_IsNotAnActiveEntry(string? entry)
    {
        ApiKeyCacheEntry.TryReadActive(entry, out var userId, out _).Should().BeFalse();
        userId.Should().Be(Guid.Empty, "a refused entry must not leave an owner behind for the caller to use");
    }

    [Fact]
    public void RevokedMark_OutlivesAnActiveEntry_SoALateValidationCannotPutTheKeyBack()
    {
        // The gateway asks identity for at most 5 seconds; a mark that lasted only as long as an entry could
        // run out while a slow validation was still on its way to Redis.
        ApiKeyCacheEntry.RevokedFor.Should().BeGreaterThan(ApiKeyCacheEntry.ActiveFor + TimeSpan.FromSeconds(5));
        ApiKeyCacheEntry.ActiveFor.Should().Be(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void RedisKey_IsTheHashUnderOnePrefix()
    {
        ApiKeyCacheEntry.RedisKey("abc123").Should().Be("apikey:abc123");
    }
}
