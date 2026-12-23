using Element.Services.Identity.Core.Application;
using Element.Services.Identity.Core.Application.Ports;
using FluentAssertions;

namespace Element.Services.UnitTests.Identity;

/// <summary>Renewing and ending a session, and the marks the gateway is owed for it (ADR 0009).</summary>
public class SessionServiceTests
{
    private readonly IdentityWorld _world = new();
    private readonly Account _account;

    public SessionServiceTests() => _account = _world.Accounts.Add();

    [Fact]
    public async Task Renewing_locks_the_session_and_hands_out_a_new_pair_of_tokens()
    {
        var opened = await SignInAsync();

        var renewed = await RenewedAsync(opened.RefreshToken);

        renewed.SessionId.Should().Be(opened.SessionId);
        renewed.RefreshToken.Should().NotBeNull().And.NotBe(opened.RefreshToken);
        _world.Journal.Should().Equal("begin", "lock session", "commit");
    }

    [Fact]
    public async Task The_same_token_twice_within_ten_seconds_gives_the_same_new_token_twice_and_changes_nothing()
    {
        var opened = await SignInAsync();
        var renewed = await RenewedAsync(opened.RefreshToken);
        _world.Clock.Now += TimeSpan.FromSeconds(9);
        _world.Journal.Clear();

        var again = await RenewedAsync(opened.RefreshToken);

        again.RefreshToken.Should().Be(renewed.RefreshToken);
        again.SessionId.Should().Be(opened.SessionId);
        again.SessionExpiresAt.Should().Be(renewed.SessionExpiresAt);
        _world.Journal.Should().Equal("begin", "lock session", "rollback");
    }

    [Fact]
    public async Task A_browser_that_loses_every_other_answer_stays_signed_in()
    {
        var held = (await SignInAsync()).RefreshToken;
        for (var renewal = 0; renewal < 4; renewal++)
        {
            _world.Clock.Now += TimeSpan.FromMinutes(15);
            await RenewedAsync(held);
            _world.Clock.Now += TimeSpan.FromSeconds(10);
            held = (await RenewedAsync(held)).RefreshToken;
        }

        _world.Clock.Now += TimeSpan.FromMinutes(15);
        (await RenewedAsync(held)).RefreshToken.Should().NotBeNull();
        _world.Sessions.Open.Should().ContainSingle();
    }

    [Fact]
    public async Task A_token_replaced_several_renewals_ago_ends_the_session_and_tells_the_gateway()
    {
        var opened = await SignInAsync();
        var thief = opened.RefreshToken;
        for (var renewal = 0; renewal < 3; renewal++)
        {
            _world.Clock.Now += TimeSpan.FromMinutes(15);
            thief = (await RenewedAsync(thief)).RefreshToken;
        }

        _world.Journal.Clear();

        (await _world.SessionService.RenewAsync(opened.RefreshToken))
            .Should().Be(new RenewalOutcome.ReuseDetected(opened.SessionId, _account.Id));

        (await _world.SessionService.RenewAsync(thief)).Should().BeOfType<RenewalOutcome.Refused>();
        _world.Gateway.EndedSessions.Should().Equal(opened.SessionId);
        _world.Journal.Take(4).Should().Equal("begin", "lock session", "commit", "mark sessions");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("nonsense")]
    public async Task Without_a_token_nobody_is_asked(string? token)
    {
        (await _world.SessionService.RenewAsync(token)).Should().BeOfType<RenewalOutcome.Refused>();
        _world.Journal.Should().BeEmpty();
    }

    [Fact]
    public async Task A_session_that_ran_out_is_refused()
    {
        var opened = await SignInAsync();
        _world.Clock.Now += IdentityWorld.Lifetimes.Idle;

        (await _world.SessionService.RenewAsync(opened.RefreshToken)).Should().BeOfType<RenewalOutcome.Refused>();
    }

    [Fact]
    public async Task Signing_out_ends_the_session_named_by_either_token_and_twice_does_nothing()
    {
        var byCookie = await SignInAsync();
        var byAccessToken = await SignInAsync();

        await _world.SessionService.SignOutAsync(byCookie.RefreshToken, sessionId: null);
        await _world.SessionService.SignOutAsync(null, byAccessToken.SessionId);
        await _world.SessionService.SignOutAsync(byCookie.RefreshToken, byAccessToken.SessionId);

        _world.Sessions.Open.Should().BeEmpty();
        _world.Gateway.EndedSessions.Should().Equal(byCookie.SessionId, byAccessToken.SessionId);
    }

    [Fact]
    public async Task An_access_token_counts_only_for_its_own_account_with_the_current_password_and_an_open_session()
    {
        var opened = await SignInAsync();
        var sessions = _world.SessionService;

        (await sessions.AcceptsAsync(_account.Id, _account.SecurityStamp, opened.SessionId)).Should().BeTrue();
        (await sessions.AcceptsAsync(_account.Id, "stamp of an older password", opened.SessionId)).Should().BeFalse();
        (await sessions.AcceptsAsync(_account.Id, null, opened.SessionId)).Should().BeFalse();
        (await sessions.AcceptsAsync(Guid.NewGuid(), _account.SecurityStamp, opened.SessionId)).Should().BeFalse();
        (await sessions.AcceptsAsync(_account.Id, _account.SecurityStamp, Guid.NewGuid())).Should().BeFalse();

        await sessions.SignOutAsync(null, opened.SessionId);
        (await sessions.AcceptsAsync(_account.Id, _account.SecurityStamp, opened.SessionId)).Should().BeFalse();
    }

    [Fact]
    public async Task A_mark_that_could_not_be_written_stays_owed_until_redis_answers()
    {
        var opened = await SignInAsync();
        _world.Gateway.RedisIsAway = true;
        await _world.SessionService.SignOutAsync(null, opened.SessionId);
        (await _world.SessionService.MarkOwedAsync()).Should().Be(0);
        _world.Sessions.Owed.Should().ContainSingle();

        _world.Gateway.RedisIsAway = false;
        (await _world.SessionService.MarkOwedAsync()).Should().Be(1);

        _world.Gateway.EndedSessions.Should().Equal(opened.SessionId);
        _world.Sessions.Owed.Should().BeEmpty();
        (await _world.SessionService.MarkOwedAsync()).Should().Be(0);
    }

    [Fact]
    public async Task A_mark_no_access_token_can_need_any_more_is_forgotten_even_while_redis_is_away()
    {
        var early = await SignInAsync();
        var late = await SignInAsync();
        _world.Gateway.RedisIsAway = true;
        await _world.SessionService.SignOutAsync(null, early.SessionId);
        _world.Clock.Now += _world.Gateway.EndedMarkLifetime;
        await _world.SessionService.SignOutAsync(null, late.SessionId);

        await _world.SessionService.MarkOwedAsync();

        _world.Sessions.Owed.Should().ContainSingle(ended => ended.SessionId == late.SessionId);
    }

    [Fact]
    public async Task Printing_the_tokens_does_not_give_them_away()
    {
        var opened = await SignInAsync();

        $"{opened}".Should().NotContain(opened.RefreshToken).And.NotContain(opened.AccessToken);
    }

    private async Task<SessionTokens> SignInAsync()
    {
        var outcome = await _world.SignInService.SignInAsync(_account.Email, IdentityWorld.Password, null, CancellationToken.None);
        _world.Journal.Clear();
        return outcome.Should().BeOfType<SignInOutcome.SignedIn>().Which.Tokens;
    }

    private async Task<SessionTokens> RenewedAsync(string? refreshToken) =>
        (await _world.SessionService.RenewAsync(refreshToken)).Should().BeOfType<RenewalOutcome.Renewed>().Which.Tokens;
}
