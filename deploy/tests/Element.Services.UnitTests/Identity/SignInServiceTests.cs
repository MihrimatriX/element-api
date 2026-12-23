using Element.Services.Identity.Core.Application;
using Element.Services.Identity.Core.Entities;
using FluentAssertions;

namespace Element.Services.UnitTests.Identity;

/// <summary>
/// The order of steps in a sign-in, which is what keeps the lockout and the session cap true. That attempts
/// sent at once really take turns is proven on PostgreSQL in IdentityConcurrencyIntegrationTests.
/// </summary>
public class SignInServiceTests
{
    private readonly IdentityWorld _world = new();

    [Fact]
    public async Task The_right_password_opens_a_session_under_the_account_lock()
    {
        var account = _world.Accounts.Add();

        var outcome = await SignInAsync(account.Email, IdentityWorld.Password);

        var signedIn = outcome.Should().BeOfType<SignInOutcome.SignedIn>().Which;
        signedIn.Account.Should().Be(account);
        signedIn.Tokens.RefreshToken.Should().StartWith("ele_rt_");
        signedIn.Tokens.SessionExpiresAt.Should().Be(IdentityWorld.Start.AddDays(14));
        _world.Sessions.Open.Should().ContainSingle(session => session.Id == signedIn.Tokens.SessionId && session.UserId == account.Id);
        _world.Accounts.ComparedAhead.Should().Equal(IdentityWorld.Password);
        _world.Journal.Should().Equal("begin", "lock", "commit");
    }

    [Fact]
    public async Task A_wrong_password_is_committed_so_the_attempt_counts()
    {
        var account = _world.Accounts.Add();

        (await SignInAsync(account.Email, "wrong")).Should().BeOfType<SignInOutcome.InvalidCredentials>();

        _world.Accounts.WrongAttempts.Should().Be(1);
        _world.Journal.Should().Equal("begin", "lock", "commit");
        _world.Sessions.Open.Should().BeEmpty();
    }

    [Fact]
    public async Task After_too_many_wrong_passwords_even_the_right_one_is_refused()
    {
        var account = _world.Accounts.Add();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await SignInAsync(account.Email, "wrong");
        }

        (await SignInAsync(account.Email, IdentityWorld.Password)).Should().BeOfType<SignInOutcome.LockedOut>();
        _world.Sessions.Open.Should().BeEmpty();
    }

    [Fact]
    public async Task An_unknown_address_costs_a_comparison_and_gets_the_same_answer_as_a_wrong_password()
    {
        (await SignInAsync("nobody@example.test", "wrong")).Should().BeOfType<SignInOutcome.InvalidCredentials>();

        _world.Accounts.ComparedWithNothing.Should().Be(1);
    }

    [Fact]
    public async Task An_account_that_was_deleted_while_the_sign_in_waited_gets_no_session()
    {
        var account = _world.Accounts.Add();
        _world.Accounts.WhileWaitingForTheLock = () => _world.Accounts.Stored.Clear();

        (await SignInAsync(account.Email, IdentityWorld.Password)).Should().BeOfType<SignInOutcome.InvalidCredentials>();
        _world.Sessions.Open.Should().BeEmpty();
    }

    [Fact]
    public async Task Without_the_captcha_nothing_is_looked_up_or_counted()
    {
        var account = _world.Accounts.Add();
        _world.Captcha.Enabled = true;

        (await SignInAsync(account.Email, "wrong")).Should().BeOfType<SignInOutcome.CaptchaRefused>();
        _world.Journal.Should().BeEmpty();

        (await SignInAsync(account.Email, IdentityWorld.Password, "human")).Should().BeOfType<SignInOutcome.SignedIn>();
    }

    [Fact]
    public async Task The_twenty_first_session_ends_the_one_used_longest_ago_and_the_gateway_hears_it_after_the_commit()
    {
        var account = _world.Accounts.Add();
        for (var signIn = 0; signIn < UserSession.MaxOpenPerAccount; signIn++)
        {
            await SignInAsync(account.Email, IdentityWorld.Password);
            _world.Clock.Now += TimeSpan.FromMinutes(1);
        }

        var oldest = _world.Sessions.Open[0].Id;
        _world.Journal.Clear();

        await SignInAsync(account.Email, IdentityWorld.Password);

        _world.Sessions.Open.Should().HaveCount(UserSession.MaxOpenPerAccount).And.NotContain(session => session.Id == oldest);
        _world.Gateway.EndedSessions.Should().Equal(oldest);
        _world.Journal.Should().Equal("begin", "lock", "commit", "mark sessions");
    }

    [Fact]
    public async Task Sessions_that_ran_out_make_room_before_an_open_one_is_ended()
    {
        var account = _world.Accounts.Add();
        await SignInAsync(account.Email, IdentityWorld.Password);
        _world.Clock.Now += IdentityWorld.Lifetimes.Idle;

        await SignInAsync(account.Email, IdentityWorld.Password);

        _world.Sessions.Open.Should().ContainSingle();
        // Nothing to mark: the access tokens of a session that ran out are long too old.
        _world.Gateway.EndedSessions.Should().BeEmpty();
    }

    private Task<SignInOutcome> SignInAsync(string email, string password, string? captcha = null) =>
        _world.SignInService.SignInAsync(email, password, captcha, CancellationToken.None);
}
