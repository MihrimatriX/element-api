using Element.Services.Identity.Core.Application;
using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Core.Entities;
using FluentAssertions;

namespace Element.Services.UnitTests.Identity;

/// <summary>
/// Issuing, listing, revoking and validating keys. The cap under requests that arrive at once is covered on
/// PostgreSQL in LearningIntegrationTests, the gateway's cache with a real Redis in GatewayApiKeyIntegrationTests.
/// </summary>
public class ApiKeyServiceTests
{
    private readonly IdentityWorld _world = new();
    private readonly Account _account;

    public ApiKeyServiceTests() => _account = _world.Accounts.Add();

    [Fact]
    public async Task Issuing_locks_the_account_and_returns_the_raw_key_once()
    {
        var issued = (await IssueAsync()).Should().BeOfType<IssueKeyOutcome.Issued>().Which;

        _world.Keys.Stored.Should().ContainSingle().Which.KeyHash.Should().Be(SecretHash.Of(issued.RawKey));
        _world.Journal.Should().Equal("begin", "lock", "commit");
        $"{issued}".Should().NotContain(issued.RawKey);
    }

    [Fact]
    public async Task A_session_from_before_a_password_change_gets_no_key_even_when_the_change_finished_while_it_waited()
    {
        _world.Accounts.WhileWaitingForTheLock = () => _world.Accounts.SetPassword(_account.Id, "AnotherPassword2!");

        (await IssueAsync()).Should().BeOfType<IssueKeyOutcome.StaleSession>();

        _world.Keys.Stored.Should().BeEmpty();
    }

    [Fact]
    public async Task A_deleted_account_gets_no_key()
    {
        _world.Accounts.WhileWaitingForTheLock = () => _world.Accounts.Stored.Clear();

        (await IssueAsync()).Should().BeOfType<IssueKeyOutcome.StaleSession>();
    }

    [Fact]
    public async Task The_twenty_first_active_key_is_refused_and_revoking_one_makes_room()
    {
        for (var key = 0; key < ApiKey.MaxActivePerAccount; key++)
        {
            (await IssueAsync()).Should().BeOfType<IssueKeyOutcome.Issued>();
        }

        (await IssueAsync()).Should().BeOfType<IssueKeyOutcome.LimitReached>();

        await _world.ApiKeyService.RevokeAsync(_account.Id, _world.Keys.Stored[0].Id);
        (await IssueAsync()).Should().BeOfType<IssueKeyOutcome.Issued>();
    }

    [Fact]
    public async Task Issuing_keeps_only_the_newest_twenty_revoked_keys()
    {
        for (var age = 0; age < 25; age++)
        {
            _world.Keys.Store(_account.Id, IdentityWorld.Start.AddDays(-age)).Key.Revoke();
        }

        await IssueAsync();

        var revoked = _world.Keys.Stored.Where(key => !key.IsActive).ToList();
        revoked.Should().HaveCount(ApiKey.MaxRevokedKept);
        revoked.Should().OnlyContain(key => key.CreatedAt > IdentityWorld.Start.AddDays(-20));
    }

    [Fact]
    public async Task Revoking_tells_the_gateway_after_the_commit_and_names_only_that_key()
    {
        var (rawKey, key) = _world.Keys.Store(_account.Id);
        _world.Keys.Store(_account.Id);

        (await _world.ApiKeyService.RevokeAsync(_account.Id, key.Id)).Should().BeTrue();

        key.IsActive.Should().BeFalse();
        // The gateway looks the key up by the same hash, so this is the entry it reads.
        _world.Gateway.RevokedKeys.Should().Equal(SecretHash.Of(rawKey));
        _world.Journal.Should().Equal("begin", "lock", "commit", "mark keys");
    }

    [Fact]
    public async Task Someone_elses_key_is_not_found_and_stays_active()
    {
        var (_, key) = _world.Keys.Store(Guid.NewGuid());

        (await _world.ApiKeyService.RevokeAsync(_account.Id, key.Id)).Should().BeFalse();

        key.IsActive.Should().BeTrue();
        _world.Gateway.RevokedKeys.Should().BeEmpty();
    }

    [Fact]
    public async Task Only_an_active_key_is_valid()
    {
        var (rawKey, key) = _world.Keys.Store(_account.Id);

        (await _world.ApiKeyService.ValidateAsync(rawKey)).Should().Be(key);
        key.Revoke();
        (await _world.ApiKeyService.ValidateAsync(rawKey)).Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ele_live_ffffffffffffffffffffffffffffffff")]
    public async Task A_blank_or_unknown_key_is_not_valid(string? rawKey)
    {
        _world.Keys.Store(_account.Id);

        (await _world.ApiKeyService.ValidateAsync(rawKey)).Should().BeNull();
    }

    [Fact]
    public async Task The_list_shows_the_users_keys_newest_first()
    {
        var (_, older) = _world.Keys.Store(_account.Id, IdentityWorld.Start.AddMinutes(-5));
        var (_, newer) = _world.Keys.Store(_account.Id);
        _world.Keys.Store(Guid.NewGuid());

        (await _world.ApiKeyService.ListAsync(_account.Id)).Should().Equal(newer, older);
    }

    private Task<IssueKeyOutcome> IssueAsync() => _world.ApiKeyService.IssueAsync(_account.Id, _account.SecurityStamp, "script", 10);
}
