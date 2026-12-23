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
    private static readonly SessionLifetimes Lifetimes = new(TimeSpan.FromDays(14), TimeSpan.FromDays(90));
    private static readonly RenewalKey Key = RenewalKey.DerivedFrom("the secret of this service");

    [Fact]
    public void Start_HandsOutARandomToken_AndStoresOnlyHashes()
    {
        var userId = Guid.NewGuid();

        var (token, session) = UserSession.Start(userId, SignIn, Lifetimes);
        var (otherToken, other) = UserSession.Start(userId, SignIn, Lifetimes);

        otherToken.Value.Should().NotBe(token.Value);
        other.Id.Should().NotBe(session.Id);

        session.UserId.Should().Be(userId);
        session.TokenHash.Should().Be(SecretHash.Of(token.Value));
        session.FamilyHash.Should().Be(token.FamilyHash);
        session.PreviousTokenHash.Should().BeNull();
        session.CreatedAt.Should().Be(SignIn);
        session.RotatedAt.Should().Be(SignIn);
        session.ExpiresAt.Should().Be(SignIn + Lifetimes.Idle);
        session.LatestEndAt.Should().Be(SignIn + Lifetimes.Longest);
    }

    [Fact]
    public void Start_WithAnIdleTimeLongerThanTheLongestLifetime_EndsAtTheLongestLifetime()
    {
        var (_, session) = UserSession.Start(Guid.NewGuid(), SignIn, new SessionLifetimes(TimeSpan.FromDays(30), TimeSpan.FromDays(7)));

        session.ExpiresAt.Should().Be(SignIn.AddDays(7));
    }

    [Fact]
    public void Lifetimes_ThatAreNotPositive_AreRefused()
    {
        var noIdleTime = () => new SessionLifetimes(TimeSpan.Zero, TimeSpan.FromDays(1));
        var noLongestTime = () => new SessionLifetimes(TimeSpan.FromDays(1), TimeSpan.Zero);

        noIdleTime.Should().Throw<ArgumentOutOfRangeException>();
        noLongestTime.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void IsOpen_UntilTheIdleTimeIsUp()
    {
        var (_, session) = UserSession.Start(Guid.NewGuid(), SignIn, Lifetimes);

        session.IsOpen(SignIn + Lifetimes.Idle - TimeSpan.FromSeconds(1)).Should().BeTrue();
        session.IsOpen(SignIn + Lifetimes.Idle).Should().BeFalse();
    }

    [Fact]
    public void TheCurrentToken_IsReplaced_AndMovesTheEndForward()
    {
        var (first, session) = UserSession.Start(Guid.NewGuid(), SignIn, Lifetimes);
        var later = SignIn.AddDays(3);

        var second = Renew(session, first, later);

        second.Value.Should().NotBe(first.Value);
        session.TokenHash.Should().Be(second.Hash);
        session.PreviousTokenHash.Should().Be(first.Hash);
        session.FamilyHash.Should().Be(first.FamilyHash);
        session.RotatedAt.Should().Be(later);
        session.ExpiresAt.Should().Be(later + Lifetimes.Idle);
        session.CreatedAt.Should().Be(SignIn);

        // And the new one is the current one now, also much later.
        Renew(session, second, later.AddDays(1)).Value.Should().NotBe(second.Value);
    }

    [Fact]
    public void ARenewal_NeverMovesTheEndPastTheLongestLifetime()
    {
        var (token, session) = UserSession.Start(Guid.NewGuid(), SignIn, Lifetimes);
        for (var day = 10; day <= 80; day += 10)
        {
            token = Renew(session, token, SignIn.AddDays(day));
        }

        session.ExpiresAt.Should().Be(SignIn + Lifetimes.Longest);
        session.Refresh(token, SignIn + Lifetimes.Longest, Lifetimes, Key).Should().BeOfType<RefreshOutcome.Expired>();
    }

    [Fact]
    public void ASessionThatRanOut_IsNotRenewed_AndStaysAsItIs()
    {
        var (token, session) = UserSession.Start(Guid.NewGuid(), SignIn, Lifetimes);

        session.Refresh(token, SignIn + Lifetimes.Idle, Lifetimes, Key).Should().BeOfType<RefreshOutcome.Expired>();

        session.TokenHash.Should().Be(token.Hash);
        session.ExpiresAt.Should().Be(SignIn + Lifetimes.Idle);
    }

    [Fact]
    public void TheReplacedToken_IsARerunForTenSeconds_AndTheftAfterThat()
    {
        var (first, session) = UserSession.Start(Guid.NewGuid(), SignIn, Lifetimes);
        var renewedAt = SignIn.AddMinutes(15);
        var second = Renew(session, first, renewedAt);

        // Whoever asks again gets what the first answer carried, however often.
        foreach (var askedAgainAt in new[] { renewedAt, renewedAt.AddSeconds(4), renewedAt.AddSeconds(10) })
        {
            session.Refresh(first, askedAgainAt, Lifetimes, Key)
                .Should().BeOfType<RefreshOutcome.JustReplaced>().Which.Next!.Value.Should().Be(second.Value);
        }

        session.Refresh(first, renewedAt.AddSeconds(10).AddMilliseconds(1), Lifetimes, Key).Should().BeOfType<RefreshOutcome.Reused>();

        // None of the four changed the session, so asking again keeps nothing open for longer.
        session.TokenHash.Should().Be(second.Hash);
        session.RotatedAt.Should().Be(renewedAt);
        session.ExpiresAt.Should().Be(renewedAt + Lifetimes.Idle);
    }

    [Fact]
    public void ATokenReplacedUnderAnotherKey_IsARerunToo_ButNoTokenIsMadeUpForIt()
    {
        // A replica with another secret renewed it (or one from before tokens were derived): what it handed out
        // cannot be named here, and any other token would end the session at the browser's next renewal.
        var (first, session) = UserSession.Start(Guid.NewGuid(), SignIn, Lifetimes);
        var renewedAt = SignIn.AddMinutes(15);
        var second = session.Refresh(first, renewedAt, Lifetimes, RenewalKey.DerivedFrom("another secret"))
            .Should().BeOfType<RefreshOutcome.Renewed>().Which.Next;

        session.Refresh(first, renewedAt, Lifetimes, Key).Should().Be(new RefreshOutcome.JustReplaced(null));

        // The session itself does not depend on the key: the token that was handed out is renewed here as well.
        Renew(session, second, renewedAt.AddMinutes(15)).Value.Should().Be(second.Next(Key).Value);
    }

    [Fact]
    public void ATokenFromTwoRenewalsAgo_IsReused_EvenRightAfterARenewal()
    {
        var (first, session) = UserSession.Start(Guid.NewGuid(), SignIn, Lifetimes);
        var second = Renew(session, first, SignIn.AddMinutes(15));
        var renewedAgain = SignIn.AddMinutes(30);
        Renew(session, second, renewedAgain);

        session.Refresh(first, renewedAgain, Lifetimes, Key).Should().BeOfType<RefreshOutcome.Reused>();
    }

    [Fact]
    public void AnEndedSession_NeedsItsMark_AsLongAsAnAccessTokenCouldStillPass()
    {
        var ended = EndedSession.At(Guid.NewGuid(), SignIn);
        var markLifetime = TimeSpan.FromMinutes(17);

        ended.NeedsMark(SignIn, markLifetime).Should().BeTrue();
        ended.NeedsMark(SignIn + markLifetime - TimeSpan.FromSeconds(1), markLifetime).Should().BeTrue();
        ended.NeedsMark(SignIn + markLifetime, markLifetime).Should().BeFalse();
    }

    private static RefreshToken Renew(UserSession session, RefreshToken token, DateTime now) =>
        session.Refresh(token, now, Lifetimes, Key).Should().BeOfType<RefreshOutcome.Renewed>().Which.Next;
}
