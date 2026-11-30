using Element.Services.Identity.Core.Entities;
using FluentAssertions;

namespace Element.Services.UnitTests.Identity;

/// <summary>
/// The rules of a web session (ADR 0009): what is stored, how long it lasts, and how a refresh token that is
/// presented again is told apart: the same browser asking twice, or a copy in someone else's hands.
/// </summary>
public class UserSessionTests
{
    private static readonly DateTime SignIn = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Idle = TimeSpan.FromDays(14);
    private static readonly TimeSpan Longest = TimeSpan.FromDays(90);

    [Fact]
    public void Start_HandsOutARandomToken_AndStoresOnlyItsHash()
    {
        var userId = Guid.NewGuid();

        var (rawToken, session) = UserSession.Start(userId, SignIn, Idle, Longest);
        var (otherToken, other) = UserSession.Start(userId, SignIn, Idle, Longest);

        rawToken.Should().StartWith("ele_rt_").And.HaveLength(UserSession.RawTokenLength);
        UserSession.LooksLikeRawToken(rawToken).Should().BeTrue();
        otherToken.Should().NotBe(rawToken);
        other.Id.Should().NotBe(session.Id);

        session.UserId.Should().Be(userId);
        session.TokenHash.Should().Be(UserSession.Hash(rawToken)).And.MatchRegex("^[0-9a-f]{64}$");
        session.TokenHash.Should().NotContain(rawToken);
        session.PreviousTokenHash.Should().BeNull();
        session.CreatedAt.Should().Be(SignIn);
        session.RotatedAt.Should().Be(SignIn);
        session.ExpiresAt.Should().Be(SignIn + Idle);
        session.LatestEndAt.Should().Be(SignIn + Longest);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ele_rt_short")]
    [InlineData("ele_live_12345678901234567890123456789012345678901")]
    public void LooksLikeRawToken_RefusesAnythingElse(string? value)
    {
        UserSession.LooksLikeRawToken(value).Should().BeFalse();
    }

    [Fact]
    public void IsOpen_UntilTheIdleTimeIsUp()
    {
        var (_, session) = UserSession.Start(Guid.NewGuid(), SignIn, Idle, Longest);

        session.IsOpen(SignIn + Idle - TimeSpan.FromSeconds(1)).Should().BeTrue();
        session.IsOpen(SignIn + Idle).Should().BeFalse();
    }

    [Fact]
    public void Renew_ReplacesTheToken_AndMovesTheEndForward()
    {
        var (firstToken, session) = UserSession.Start(Guid.NewGuid(), SignIn, Idle, Longest);
        var later = SignIn.AddDays(3);

        var secondToken = session.Renew(later, Idle);

        secondToken.Should().NotBe(firstToken);
        session.TokenHash.Should().Be(UserSession.Hash(secondToken));
        session.PreviousTokenHash.Should().Be(UserSession.Hash(firstToken));
        session.RotatedAt.Should().Be(later);
        session.ExpiresAt.Should().Be(later + Idle);
        session.CreatedAt.Should().Be(SignIn);
    }

    [Fact]
    public void Renew_NeverMovesTheEndPastTheLongestLifetime()
    {
        var (_, session) = UserSession.Start(Guid.NewGuid(), SignIn, Idle, Longest);
        var nearTheEnd = SignIn.AddDays(85);

        session.Renew(nearTheEnd, Idle);

        session.ExpiresAt.Should().Be(SignIn + Longest);
        session.IsOpen(SignIn + Longest).Should().BeFalse();
    }

    [Fact]
    public void Start_WithAnIdleTimeLongerThanTheLongestLifetime_EndsAtTheLongestLifetime()
    {
        var (_, session) = UserSession.Start(Guid.NewGuid(), SignIn, TimeSpan.FromDays(30), TimeSpan.FromDays(7));

        session.ExpiresAt.Should().Be(SignIn.AddDays(7));
    }

    [Fact]
    public void StandingOf_TheCurrentToken_IsCurrent_BeforeAndAfterARenewal()
    {
        var (firstToken, session) = UserSession.Start(Guid.NewGuid(), SignIn, Idle, Longest);
        session.StandingOf(UserSession.Hash(firstToken), SignIn.AddMinutes(15)).Should().Be(RefreshTokenStanding.Current);

        var secondToken = session.Renew(SignIn.AddMinutes(15), Idle);

        session.StandingOf(UserSession.Hash(secondToken), SignIn.AddDays(1)).Should().Be(RefreshTokenStanding.Current);
    }

    [Fact]
    public void StandingOf_TheReplacedToken_IsARerunForTenSeconds_AndTheftAfterThat()
    {
        var (firstToken, session) = UserSession.Start(Guid.NewGuid(), SignIn, Idle, Longest);
        var renewedAt = SignIn.AddMinutes(15);
        session.Renew(renewedAt, Idle);
        var replaced = UserSession.Hash(firstToken);

        session.StandingOf(replaced, renewedAt).Should().Be(RefreshTokenStanding.JustReplaced);
        session.StandingOf(replaced, renewedAt + UserSession.ReplacedTokenGrace).Should().Be(RefreshTokenStanding.JustReplaced);
        session.StandingOf(replaced, renewedAt + UserSession.ReplacedTokenGrace + TimeSpan.FromMilliseconds(1))
            .Should().Be(RefreshTokenStanding.Reused);
    }

    [Fact]
    public void StandingOf_ATokenFromTwoRenewalsAgo_IsReused_EvenRightAfterARenewal()
    {
        var (firstToken, session) = UserSession.Start(Guid.NewGuid(), SignIn, Idle, Longest);
        session.Renew(SignIn.AddMinutes(15), Idle);
        var renewedAgain = SignIn.AddMinutes(30);
        session.Renew(renewedAgain, Idle);

        session.StandingOf(UserSession.Hash(firstToken), renewedAgain).Should().Be(RefreshTokenStanding.Reused);
    }
}
