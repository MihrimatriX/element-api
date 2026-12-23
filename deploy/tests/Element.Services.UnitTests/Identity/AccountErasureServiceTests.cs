using Element.Services.Identity.Core.Application;
using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Core.Entities;
using FluentAssertions;

namespace Element.Services.UnitTests.Identity;

/// <summary>
/// Deleting an account: the confirmation, the order of steps and the second announcement (ADR 0006). The
/// outbox and the consumers of the other services are covered in IdentityAccountErasureIntegrationTests.
/// </summary>
public class AccountErasureServiceTests
{
    private const string Phrase = "HESABIMI SİL";
    private static readonly TimeSpan After = TimeSpan.FromMinutes(30);
    private readonly IdentityWorld _world = new();
    private readonly Account _account;

    public AccountErasureServiceTests() => _account = _world.Accounts.Add();

    [Fact]
    public async Task Deleting_announces_inside_the_transaction_and_tells_the_gateway_after_it()
    {
        await _world.SignInService.SignInAsync(_account.Email, IdentityWorld.Password, null, CancellationToken.None);
        var sessionId = _world.Sessions.Open.Single().Id;
        var (_, key) = _world.Keys.Store(_account.Id);
        _world.Journal.Clear();

        (await DeleteAsync(IdentityWorld.Password, Phrase)).Should().Be(DeleteAccountOutcome.Deleted);

        _world.Accounts.Stored.Should().BeEmpty();
        _world.Erasures.Stored.Should().ContainSingle(erasure => erasure.UserId == _account.Id && erasure.DeletedAt == IdentityWorld.Start);
        _world.Gateway.RevokedKeys.Should().Equal(key.KeyHash);
        _world.Gateway.EndedSessions.Should().Equal(sessionId);
        _world.Journal.Should().Equal("begin", "lock", "announce", "commit", "mark keys", "mark sessions");
    }

    [Theory]
    [InlineData("hesabımı sil")]
    [InlineData("HESABIMI SIL")]
    [InlineData("HESABIMI SİL ")]
    [InlineData("")]
    public async Task Without_the_exact_phrase_not_even_the_password_is_compared(string typed)
    {
        (await DeleteAsync("wrong", typed)).Should().Be(DeleteAccountOutcome.NotConfirmed);

        _world.Accounts.WrongAttempts.Should().Be(0);
        _world.Accounts.ComparedAhead.Should().BeEmpty();
        _world.Accounts.Stored.Should().ContainKey(_account.Id);
    }

    [Fact]
    public async Task A_wrong_password_counts_toward_the_lockout_and_deletes_nothing()
    {
        (await DeleteAsync("wrong", Phrase)).Should().Be(DeleteAccountOutcome.NotConfirmed);
        _world.Accounts.ComparedAhead.Should().Equal("wrong");
        _world.Journal.Should().Equal("begin", "lock", "commit");
        for (var attempt = 1; attempt < 5; attempt++)
        {
            await DeleteAsync("wrong", Phrase);
        }

        (await DeleteAsync(IdentityWorld.Password, Phrase)).Should().Be(DeleteAccountOutcome.LockedOut);
        _world.Accounts.Stored.Should().ContainKey(_account.Id);
        _world.Erasures.Announced.Should().BeEmpty();
    }

    [Fact]
    public async Task A_deletion_that_fails_is_rolled_back_and_the_gateway_hears_nothing()
    {
        _world.Keys.Store(_account.Id);
        _world.Accounts.DeleteFails = true;

        (await DeleteAsync(IdentityWorld.Password, Phrase)).Should().Be(DeleteAccountOutcome.Failed);

        _world.Journal.Should().Equal("begin", "lock", "announce", "rollback");
        _world.Gateway.RevokedKeys.Should().BeEmpty();
    }

    [Fact]
    public async Task Of_two_deletions_the_second_finds_the_account_gone()
    {
        _world.Accounts.WhileWaitingForTheLock = () => _world.Accounts.Stored.Clear();

        (await DeleteAsync(IdentityWorld.Password, Phrase)).Should().Be(DeleteAccountOutcome.AccountGone);
        _world.Erasures.Announced.Should().BeEmpty();
    }

    [Fact]
    public async Task The_follow_up_is_announced_once_and_not_before_its_time()
    {
        await DeleteAsync(IdentityWorld.Password, Phrase);
        _world.Clock.Now += After - TimeSpan.FromSeconds(1);
        (await FollowUpAsync()).Should().Be(0);

        _world.Clock.Now += TimeSpan.FromSeconds(1);
        (await FollowUpAsync()).Should().Be(1);
        (await FollowUpAsync()).Should().Be(0);

        _world.Erasures.Announced.Should().Equal(_account.Id, _account.Id);
        _world.Erasures.Stored.Single().FollowUpSentAt.Should().Be(IdentityWorld.Start + After);
        _world.Erasures.PurgedBefore.Should().Be(_world.Clock.Now - AccountErasure.KeptFor);
    }

    private Task<DeleteAccountOutcome> DeleteAsync(string password, string phrase) =>
        _world.AccountErasureService.DeleteAsync(_account.Id, password, phrase);

    private Task<int> FollowUpAsync() => _world.AccountErasureService.SendDueFollowUpsAsync(After, CancellationToken.None);
}
