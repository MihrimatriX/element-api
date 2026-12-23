using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Element.Services.Identity.Core.Entities;
using FluentAssertions;

namespace Element.Services.UnitTests.Identity;

/// <summary>
/// The refresh token (ADR 0009): recognisable, one family through all renewals of a session, random at sign-in, and
/// followed by a token that only a server with the key can make, and makes again when it is asked again.
/// </summary>
public class RefreshTokenTests
{
    private const string ServerSecret = "the secret of this service";
    private static readonly RenewalKey Key = RenewalKey.DerivedFrom(ServerSecret);

    [Fact]
    public void A_new_token_is_random_and_has_the_form_the_browser_already_knows()
    {
        var token = RefreshToken.NewFamily();
        var other = RefreshToken.NewFamily();

        token.Value.Should().MatchRegex("^ele_rt_[A-Za-z0-9_-]{43}$");
        other.Value.Should().NotBe(token.Value);
        other.FamilyHash.Should().NotBe(token.FamilyHash);
    }

    [Fact]
    public void The_next_token_shares_the_family_and_nothing_else()
    {
        var first = RefreshToken.NewFamily();

        var second = first.Next(Key);
        var third = second.Next(Key);

        new[] { first.Value, second.Value, third.Value }.Should().OnlyHaveUniqueItems();
        new[] { first.Hash, second.Hash, third.Hash }.Should().OnlyHaveUniqueItems();
        third.FamilyHash.Should().Be(first.FamilyHash);
    }

    [Fact]
    public void The_next_token_is_the_same_every_time_on_every_replica_that_shares_the_secret()
    {
        var sent = RefreshToken.NewFamily();
        var cameBack = RefreshToken.Parse(sent.Value)!;

        cameBack.Next(RenewalKey.DerivedFrom(ServerSecret)).Value.Should().Be(sent.Next(Key).Value);
    }

    [Fact]
    public void The_next_token_cannot_be_made_from_the_old_one_with_anything_but_the_key()
    {
        var old = RefreshToken.NewFamily();
        var next = old.Next(Key).Value;

        old.Next(RenewalKey.DerivedFrom("a guess")).Value.Should().NotBe(next);
        // Neither the bare hash, which is what the database holds, nor the secret used directly leads there: the
        // key of this one purpose does.
        SecretPart(next).Should().NotBe(Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(old.Value))[..16]))
            .And.NotBe(Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(ServerSecret), Encoding.ASCII.GetBytes(old.Value))[..16]));
    }

    /// <summary>
    /// Computed once with Node's crypto (hkdfSync and createHmac). A change of the derivation, or of the label
    /// that keeps this key apart from every other use of the secret, shows here. During a rollout it would make old and
    /// new replicas disagree about the next token.
    /// </summary>
    [Fact]
    public void The_derivation_stays_as_it_is() =>
        RefreshToken.Parse("ele_rt_AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8")!.Next(Key).Value
            .Should().Be("ele_rt_AAECAwQFBgcICQoLDA0OD6eQPWJqNx10oXjKRZIKEL0");

    [Fact]
    public void A_token_that_comes_back_from_the_browser_is_the_one_that_was_sent()
    {
        var sent = RefreshToken.NewFamily().Next(Key);

        var back = RefreshToken.Parse(sent.Value)!;

        back.Hash.Should().Be(sent.Hash).And.Be(SecretHash.Of(sent.Value));
        back.FamilyHash.Should().Be(sent.FamilyHash);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ele_rt_short")]
    [InlineData("ele_live_12345678901234567890123456789012345678901")]
    [InlineData("ele_rt_123456789012345678901234567890123456789012345")]
    [InlineData("ele_rt_!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!")]
    public void Anything_else_is_not_a_token(string? value) => RefreshToken.Parse(value).Should().BeNull();

    [Fact]
    public void Printing_a_token_does_not_give_it_away()
    {
        var token = RefreshToken.NewFamily();

        $"{token}".Should().NotContain(token.Value[RefreshToken.Prefix.Length..]);
    }

    private static string SecretPart(string token) =>
        Convert.ToHexString(Base64Url.DecodeFromChars(token.AsSpan(RefreshToken.Prefix.Length))[16..]);
}
