using Element.Services.Identity.Core.Entities;
using FluentAssertions;

namespace Element.Services.UnitTests.Identity;

/// <summary>The only form in which this service keeps a secret it handed out.</summary>
public class SecretHashTests
{
    [Fact]
    public void A_hash_is_the_lowercase_sha256_hex_of_the_secret()
    {
        // echo -n abc | sha256sum: stored rows and the gateway's Redis keys depend on exactly this form.
        SecretHash.Of("abc").Value.Should().Be("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
        SecretHash.Of("abd").Should().NotBe(SecretHash.Of("abc"));
    }

    [Fact]
    public void A_stored_hash_equals_and_matches_the_hash_it_was_stored_from()
    {
        var stored = SecretHash.FromStored(SecretHash.Of("abc").Value);

        stored.Should().Be(SecretHash.Of("abc"));
        stored.Matches(SecretHash.Of("abc")).Should().BeTrue();
        stored.Matches(SecretHash.Of("abd")).Should().BeFalse();
        stored.Matches(SecretHash.FromStored("ba78")).Should().BeFalse();
        stored.Matches(null).Should().BeFalse();
    }
}
