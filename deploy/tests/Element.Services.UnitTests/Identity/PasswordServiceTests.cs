using Element.Services.Identity.Core.Application;
using Element.Services.Identity.Core.Application.Ports;
using FluentAssertions;

namespace Element.Services.UnitTests.Identity;

/// <summary>A new password cuts off everything the old one opened, and a reset link says nothing about who has an account.</summary>
public class PasswordServiceTests
{
    private const string NewPassword = "AnotherPassword2!";
    private readonly IdentityWorld _world = new();
    private readonly Account _account;

    public PasswordServiceTests() => _account = _world.Accounts.Add();

    [Fact]
    public async Task Changing_the_password_ends_sessions_keys_and_webhooks_in_one_transaction_and_tells_the_gateway_after_it()
    {
        await RegisterHookAsync(_account);
        var someoneElse = _world.Accounts.Add("grace@example.test");
        await RegisterHookAsync(someoneElse);
        var sessionId = await SignInAsync();
        var (_, key) = _world.Keys.Store(_account.Id);
        var (_, someoneElses) = _world.Keys.Store(Guid.NewGuid());

        var outcome = await _world.PasswordService.ChangeAsync(_account.Id, IdentityWorld.Password, NewPassword);

        outcome.Should().Be(NewPasswordOutcome.Changed);
        _world.Sessions.Open.Should().BeEmpty();
        key.IsActive.Should().BeFalse();
        someoneElses.IsActive.Should().BeTrue();
        _world.Webhooks.Stored.Should().ContainSingle().Which.UserId.Should().Be(someoneElse.Id);
        _world.Gateway.RevokedKeys.Should().Equal(key.KeyHash);
        _world.Gateway.EndedSessions.Should().Equal(sessionId);
        _world.Journal.Should().Equal("begin", "lock", "commit", "mark keys", "mark sessions");
    }

    [Fact]
    public async Task A_wrong_current_password_counts_like_a_failed_sign_in_and_changes_nothing()
    {
        await SignInAsync();

        (await _world.PasswordService.ChangeAsync(_account.Id, "wrong", NewPassword)).Should().Be(NewPasswordOutcome.Refused);

        _world.Accounts.WrongAttempts.Should().Be(1);
        _world.Accounts.ComparedAhead.Should().EndWith("wrong");
        _world.Journal.Should().Equal("begin", "lock", "commit");
        _world.Sessions.Open.Should().ContainSingle();
    }

    [Fact]
    public async Task Guessing_the_current_password_locks_the_account()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await _world.PasswordService.ChangeAsync(_account.Id, "wrong", NewPassword);
        }

        (await _world.PasswordService.ChangeAsync(_account.Id, IdentityWorld.Password, NewPassword)).Should().Be(NewPasswordOutcome.LockedOut);
    }

    [Fact]
    public async Task A_new_password_that_is_not_acceptable_leaves_sessions_keys_and_webhooks_alone()
    {
        await RegisterHookAsync(_account);
        await SignInAsync();
        var (_, key) = _world.Keys.Store(_account.Id);

        (await _world.PasswordService.ChangeAsync(_account.Id, IdentityWorld.Password, "short")).Should().Be(NewPasswordOutcome.Refused);

        key.IsActive.Should().BeTrue();
        _world.Webhooks.Stored.Should().ContainSingle();
        _world.Sessions.Open.Should().ContainSingle();
        _world.Gateway.EndedSessions.Should().BeEmpty();
    }

    [Fact]
    public async Task An_account_that_was_deleted_meanwhile_is_gone()
    {
        _world.Accounts.Stored.Clear();

        (await _world.PasswordService.ChangeAsync(_account.Id, IdentityWorld.Password, NewPassword)).Should().Be(NewPasswordOutcome.AccountGone);
    }

    [Fact]
    public async Task A_reset_link_goes_to_the_account_without_waiting_and_at_most_once_in_two_minutes()
    {
        await AskForALinkAsync(_account.Email);
        await AskForALinkAsync(_account.Email);

        _world.Mail.InBackground.Should().ContainSingle().Which.Body.Should().Contain(
            $"https://web.example/reset-password#email=ada%40example.test&token=reset-{_account.Id}");
        _world.Mail.WaitedFor.Should().BeEmpty();

        _world.Clock.Now += TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(1);
        await AskForALinkAsync(_account.Email);
        _world.Mail.InBackground.Should().HaveCount(2);
    }

    [Fact]
    public async Task Asking_for_a_link_for_an_unknown_address_looks_the_same_and_sends_nothing()
    {
        (await AskForALinkAsync("nobody@example.test")).Should().Be(await AskForALinkAsync(_account.Email));

        _world.Mail.InBackground.Should().ContainSingle(mail => mail.To == _account.Email);
    }

    [Fact]
    public async Task Without_an_smtp_server_there_is_no_reset_link()
    {
        _world.Mail.Enabled = false;

        (await AskForALinkAsync(_account.Email)).Should().Be(MailRequestOutcome.MailNotConfigured);
    }

    [Fact]
    public async Task A_reset_cuts_everything_off_like_a_change()
    {
        await RegisterHookAsync(_account);
        var sessionId = await SignInAsync();
        var (_, key) = _world.Keys.Store(_account.Id);

        (await _world.PasswordService.ResetAsync(_account.Email, $"reset-{_account.Id}", NewPassword)).Should().Be(NewPasswordOutcome.Changed);

        key.IsActive.Should().BeFalse();
        _world.Webhooks.Stored.Should().BeEmpty();
        _world.Gateway.EndedSessions.Should().Equal(sessionId);
        _world.Journal.Should().Equal("begin", "lock", "commit", "mark keys", "mark sessions");
    }

    [Fact]
    public async Task A_bad_link_and_an_unknown_address_are_the_same_refusal()
    {
        (await _world.PasswordService.ResetAsync(_account.Email, "made-up", NewPassword)).Should().Be(NewPasswordOutcome.Refused);
        (await _world.PasswordService.ResetAsync("nobody@example.test", "made-up", NewPassword)).Should().Be(NewPasswordOutcome.Refused);
    }

    private Task<MailRequestOutcome> AskForALinkAsync(string email) => _world.PasswordService.SendResetLinkAsync(email);

    private Task RegisterHookAsync(Account account) =>
        _world.WebhookService.RegisterAsync(account.Id, account.SecurityStamp, "https://hooks.example.com/element", "s", ["order.updated"]);

    private async Task<Guid> SignInAsync()
    {
        await _world.SignInService.SignInAsync(_account.Email, IdentityWorld.Password, null, CancellationToken.None);
        _world.Journal.Clear();
        return _world.Sessions.Open.Single().Id;
    }
}
