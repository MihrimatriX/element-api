using Element.Gateway.Callers;
using FluentAssertions;

namespace Element.Gateway.Tests;

/// <summary>Who an API key turns out to be: form, memory, identity-service, quota, and what happens when one of them is away.</summary>
public class ApiKeyAuthenticatorTests
{
    private static readonly ApiKey Key = ApiKey.Parse(ApiKeyTests.Valid)!;
    private static readonly ApiKeyOwner Owner = new(Guid.Parse("3f2c1d9e-8f5b-4c1a-9a57-0d6f0b1c2e11"), 10);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task NoKey_IsAMissingKey(string presented) =>
        (await CheckAsync(new(), new(Owner), presented)).Should().Be(new CallerCheck.KeyMissing());

    [Fact]
    public async Task SomethingElse_IsAMalformedKey_AndNobodyIsAsked()
    {
        var identity = new FakeKeyDirectory(Owner);

        (await CheckAsync(new FakeCallerStore { Down = true }, identity, "invalid_format_key"))
            .Should().Be(new CallerCheck.KeyMalformed());
        identity.Asked.Should().Be(0);
    }

    [Fact]
    public async Task AKeyIdentityConfirms_IsItsOwner_WithTheOwnersQuota()
    {
        var owner = new ApiKeyOwner(Guid.NewGuid(), 20);

        (await CheckAsync(new(), new(owner))).Should().Be(new CallerCheck.Accepted(owner.UserId, new QuotaUsage(20, 1)));
    }

    [Fact]
    public async Task AKeyIdentityDoesNotKnow_IsRefused_AndNotRemembered()
    {
        var store = new FakeCallerStore();

        (await CheckAsync(store, new(owner: null))).Should().Be(new CallerCheck.KeyInvalid());
        store.Keys.Should().BeEmpty();
        store.Counted.Should().BeEmpty();
    }

    [Fact]
    public async Task ARememberedOwner_IsUsed_WithoutAskingIdentity()
    {
        var identity = new FakeKeyDirectory(new ApiKeyOwner(Guid.NewGuid(), 10));
        var store = new FakeCallerStore { AlreadyUsed = 2 };
        store.Keys[Key.Hash] = new RememberedKey.Confirmed(new ApiKeyOwner(Owner.UserId, 7));

        // The per-second limit is still counted on every request, with the remembered limit.
        (await CheckAsync(store, identity)).Should().Be(new CallerCheck.Accepted(Owner.UserId, new QuotaUsage(7, 3)));
        identity.Asked.Should().Be(0);
    }

    [Fact]
    public async Task ARememberedOwner_KeepsWorking_WhileIdentityIsDown()
    {
        var store = new FakeCallerStore();
        store.Keys[Key.Hash] = new RememberedKey.Confirmed(Owner);

        (await CheckAsync(store, FakeKeyDirectory.Down)).Should().BeOfType<CallerCheck.Accepted>();
    }

    [Fact]
    public async Task ARevokedKey_IsRefused_WithoutAskingIdentity_AndWithoutUsingTheQuota()
    {
        // identity-service wrote the mark when the key was revoked; even an identity that still said
        // "active" (it cannot, the mark is written after its commit) would not be asked.
        var identity = new FakeKeyDirectory(Owner);
        var store = new FakeCallerStore();
        store.Keys[Key.Hash] = new RememberedKey.Revoked();

        (await CheckAsync(store, identity)).Should().Be(new CallerCheck.KeyInvalid());
        identity.Asked.Should().Be(0);
        store.Counted.Should().BeEmpty();
    }

    [Fact]
    public async Task AConfirmedKey_IsAskedAboutOnce()
    {
        var identity = new FakeKeyDirectory(Owner);
        var store = new FakeCallerStore();

        await CheckAsync(store, identity);
        await CheckAsync(store, identity);

        identity.Asked.Should().Be(1);
        store.Keys[Key.Hash].Should().Be(new RememberedKey.Confirmed(Owner));
    }

    [Fact]
    public async Task ARevocationDuringTheCheck_IsNotForgotten()
    {
        // The answer "active" was already on its way when the key was revoked. This request is let through; the next is not.
        var store = new FakeCallerStore();
        var identity = new FakeKeyDirectory(Owner) { Meanwhile = () => store.Keys[Key.Hash] = new RememberedKey.Revoked() };

        (await CheckAsync(store, identity)).Should().BeOfType<CallerCheck.Accepted>();
        (await CheckAsync(store, identity)).Should().Be(new CallerCheck.KeyInvalid());
    }

    [Fact]
    public async Task AMemoryThatCannotBeUsed_CostsAQuestion_NotTheRequest()
    {
        var identity = new FakeKeyDirectory(Owner);
        var store = new FakeCallerStore { KeysUnreadable = true, KeysUnwritable = true };

        (await CheckAsync(store, identity)).Should().BeOfType<CallerCheck.Accepted>();
        identity.Asked.Should().Be(1);
    }

    [Fact]
    public async Task IdentityBeingAway_IsNotABadKey() =>
        (await CheckAsync(new(), FakeKeyDirectory.Down)).Should().Be(new CallerCheck.IdentityUnavailable());

    [Fact]
    public async Task TheEleventhRequestOfASecond_IsOverTheQuota()
    {
        var store = new FakeCallerStore { AlreadyUsed = 10 };

        (await CheckAsync(store, new(Owner))).Should().Be(new CallerCheck.QuotaExceeded(new QuotaUsage(10, 11)));
    }

    [Fact]
    public async Task ARequestThatCannotBeCounted_IsRefused() =>
        (await CheckAsync(new FakeCallerStore { Down = true }, new(Owner)))
            .Should().Be(new CallerCheck.CallerStoreUnavailable());

    [Fact]
    public async Task EachKeyHasItsOwnQuota_AndANewSecondStartsANewOne()
    {
        var clock = new ManualClock();
        var store = new FakeCallerStore();
        var keys = new ApiKeyAuthenticator(store, new FakeKeyDirectory(new ApiKeyOwner(Owner.UserId, 1)), new CallerQuota(store, clock));
        Task<CallerCheck> With(string key) => keys.CheckAsync(key, CancellationToken.None);

        (await With(ApiKeyTests.Valid)).Should().BeOfType<CallerCheck.Accepted>();
        (await With(ApiKeyTests.Valid)).Should().BeOfType<CallerCheck.QuotaExceeded>();
        // Another key of the same account.
        (await With("ele_live_abcdefabcdefabcdefabcdefabcdefab")).Should().BeOfType<CallerCheck.Accepted>();

        clock.Now += TimeSpan.FromSeconds(1);
        (await With(ApiKeyTests.Valid)).Should().BeOfType<CallerCheck.Accepted>();
    }

    [Fact]
    public async Task ACallerThatLeft_IsNotAnswered()
    {
        using var left = new CancellationTokenSource();
        await left.CancelAsync();
        var store = new FakeCallerStore();
        var keys = new ApiKeyAuthenticator(store, new FakeKeyDirectory(Owner), new CallerQuota(store, new ManualClock()));

        await keys.Invoking(check => check.CheckAsync(ApiKeyTests.Valid, left.Token)).Should().ThrowAsync<OperationCanceledException>();
    }

    private static Task<CallerCheck> CheckAsync(
        FakeCallerStore store, FakeKeyDirectory identity, string presented = ApiKeyTests.Valid) =>
        new ApiKeyAuthenticator(store, identity, new CallerQuota(store, new ManualClock()))
            .CheckAsync(presented, CancellationToken.None);
}
