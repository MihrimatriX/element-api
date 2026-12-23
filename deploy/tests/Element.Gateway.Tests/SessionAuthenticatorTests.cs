using Element.Gateway.Callers;
using FluentAssertions;

namespace Element.Gateway.Tests;

/// <summary>Whether a web session may call a protected route once its token was read (ADR 0009).</summary>
public class SessionAuthenticatorTests
{
    private static readonly WebSessionIdentity Session = new(SessionTokenReaderTests.Account, SessionTokenReaderTests.Session);

    [Fact]
    public async Task AValidToken_IsTheAccount_AndCountsForTheAccount()
    {
        var store = new FakeCallerStore();

        (await CheckAsync(store, Session)).Should().Be(new CallerCheck.Accepted(Session.UserId, new QuotaUsage(10, 1)));
        // The quota is the account's: every tab and browser of one user counts toward the same ten per second.
        store.Counted.Should().Equal($"user:{Session.UserId:N}");
    }

    [Fact]
    public async Task NoValidToken_IsNoSession() =>
        (await CheckAsync(new(), presented: null)).Should().Be(new CallerCheck.SessionEnded());

    [Fact]
    public async Task ASessionIdentityEnded_IsRefused_AndDoesNotUseTheQuota()
    {
        var store = new FakeCallerStore();
        store.EndedSessions.Add(Session.SessionId);

        (await CheckAsync(store, Session)).Should().Be(new CallerCheck.SessionEnded());
        store.Counted.Should().BeEmpty();
    }

    [Fact]
    public async Task NotKnowingWhetherASessionEnded_IsARefusal_EvenWhenTheQuotaCouldBeCounted() =>
        (await CheckAsync(new FakeCallerStore { SessionsUnreadable = true }, Session))
            .Should().Be(new CallerCheck.CallerStoreUnavailable());

    [Fact]
    public async Task TheEleventhRequestOfASecond_IsOverTheQuota() =>
        (await CheckAsync(new FakeCallerStore { AlreadyUsed = 10 }, Session))
            .Should().Be(new CallerCheck.QuotaExceeded(new QuotaUsage(10, 11)));

    private static Task<CallerCheck> CheckAsync(FakeCallerStore store, WebSessionIdentity? presented) =>
        new SessionAuthenticator(store, new CallerQuota(store, new ManualClock())).CheckAsync(presented);
}
