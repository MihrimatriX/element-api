using Element.Services.Identity.Core.Application;
using FluentAssertions;

namespace Element.Services.UnitTests.Identity;

public class EmailVerificationServiceTests
{
    private readonly IdentityWorld _world = new();

    [Fact]
    public async Task The_link_is_sent_once_in_two_minutes_and_its_token_verifies_the_address()
    {
        var account = _world.Accounts.Add();

        (await SendAsync(account.Id)).Should().Be(MailRequestOutcome.Accepted);
        (await SendAsync(account.Id)).Should().Be(MailRequestOutcome.Accepted);

        _world.Mail.WaitedFor.Should().ContainSingle().Which.Body.Should().Contain(
            $"https://web.example/verify-email#email=ada%40example.test&token=verify-{account.Id}");
        (await _world.EmailVerificationService.VerifyAsync(account.Email, $"verify-{account.Id}")).Should().BeTrue();
        _world.Accounts.Stored[account.Id].EmailConfirmed.Should().BeTrue();
    }

    [Fact]
    public async Task A_link_the_mail_server_did_not_take_is_not_called_sent_and_the_next_try_sends_it()
    {
        var account = _world.Accounts.Add();
        _world.Mail.Takes = false;

        (await SendAsync(account.Id)).Should().Be(MailRequestOutcome.MailNotTaken);
        (await SendAsync(account.Id)).Should().Be(MailRequestOutcome.MailNotTaken, "nothing went out, so there is nothing to be quiet about");

        _world.Mail.Takes = true;
        (await SendAsync(account.Id)).Should().Be(MailRequestOutcome.Accepted);
        _world.Mail.WaitedFor.Should().ContainSingle();
    }

    [Fact]
    public async Task A_verified_address_gets_no_mail()
    {
        var account = _world.Accounts.Add(confirmed: true);

        (await SendAsync(account.Id)).Should().Be(MailRequestOutcome.Accepted);

        _world.Mail.WaitedFor.Should().BeEmpty();
    }

    [Fact]
    public async Task A_reset_link_does_not_use_up_the_verification_link()
    {
        var account = _world.Accounts.Add();
        await _world.PasswordService.SendResetLinkAsync(account.Email);

        await SendAsync(account.Id);

        _world.Mail.WaitedFor.Should().ContainSingle();
    }

    [Fact]
    public async Task A_bad_link_and_an_unknown_address_are_the_same_refusal_and_change_nothing()
    {
        var account = _world.Accounts.Add();

        (await _world.EmailVerificationService.VerifyAsync(account.Email, "made-up")).Should().BeFalse();
        (await _world.EmailVerificationService.VerifyAsync("nobody@example.test", "made-up")).Should().BeFalse();

        _world.Journal.Should().Equal("begin", "lock", "rollback");
    }

    [Fact]
    public async Task Without_an_smtp_server_or_an_account_there_is_no_link()
    {
        (await SendAsync(Guid.NewGuid())).Should().Be(MailRequestOutcome.AccountGone);

        _world.Mail.Enabled = false;
        (await SendAsync(Guid.NewGuid())).Should().Be(MailRequestOutcome.MailNotConfigured);
    }

    private Task<MailRequestOutcome> SendAsync(Guid userId) => _world.EmailVerificationService.SendLinkAsync(userId, CancellationToken.None);
}
