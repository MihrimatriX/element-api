using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Core.Entities;

namespace Element.Services.Identity.Core.Application;

/// <summary>What presenting a refresh token came to.</summary>
public abstract record RenewalOutcome
{
    private RenewalOutcome()
    {
    }

    public sealed record Renewed(SessionTokens Tokens) : RenewalOutcome;

    /// <summary>No token, one that nobody knows, or a session that is over.</summary>
    public sealed record Refused : RenewalOutcome;

    /// <summary>A token that had been replaced: it was copied, so the session is ended for everyone who holds one.</summary>
    public sealed record ReuseDetected(Guid SessionId, Guid UserId) : RenewalOutcome;
}

/// <summary>
/// The life of a web session (ADR 0009): open at sign-in, renew with the refresh token, end. The rules are on
/// <see cref="UserSession"/>. The gateway trusts an access token until it runs out, so a session that ends early
/// is also marked in the gateway's Redis: at once by the request that ended it, and again by
/// <see cref="MarkOwedAsync"/>, which finds the marks a request could not write.
/// </summary>
public sealed class SessionService(
    ISessionRepository sessions,
    IAccounts accounts,
    IAccessTokens accessTokens,
    IGatewayKeyCache gateway,
    ITransactions transactions,
    SessionLifetimes lifetimes,
    RenewalKey renewalKey,
    TimeProvider clock)
{
    /// <summary>Marks written per run of <see cref="MarkOwedAsync"/>; the rest wait for the next run.</summary>
    public const int OwedMarksBatchSize = 200;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Opens a session for an account the caller's transaction has locked and whose password it has checked.
    /// Sessions that ran out are removed on the way, and at <see cref="UserSession.MaxOpenPerAccount"/> the
    /// ones used longest ago are ended to make room. After its commit the caller passes those to
    /// <see cref="TellGatewayAsync"/>.
    /// </summary>
    public async Task<(SessionTokens Tokens, IReadOnlyList<Guid> CrowdedOut)> OpenAsync(Account account)
    {
        var now = Now;
        await sessions.RemoveExpiredAsync(account.Id, now);
        var crowdedOut = await sessions.EndLongestUnusedAsync(account.Id, keep: UserSession.MaxOpenPerAccount - 1, now);
        var (token, session) = UserSession.Start(account.Id, now, lifetimes);
        sessions.Add(session);
        return (TokensFor(account, session, token), crowdedOut);
    }

    /// <summary>
    /// Trades a refresh token for a new access token and a new refresh token. The session row is locked first, so
    /// two requests with the same token take turns: the second one sees what the first left behind and is given
    /// the same new token.
    /// </summary>
    public async Task<RenewalOutcome> RenewAsync(string? rawRefreshToken)
    {
        if (RefreshToken.Parse(rawRefreshToken) is not { } presented)
        {
            return new RenewalOutcome.Refused();
        }

        await using var transaction = await transactions.BeginAsync();
        var session = await sessions.LockByTokenAsync(presented);
        var account = session is null ? null : await accounts.FindAsync(session.UserId);
        if (session is null || account is null)
        {
            return new RenewalOutcome.Refused();
        }

        var now = Now;
        switch (session.Refresh(presented, now, lifetimes, renewalKey))
        {
            case RefreshOutcome.Renewed renewed:
                await transaction.CommitAsync();
                return new RenewalOutcome.Renewed(TokensFor(account, session, renewed.Next));

            case RefreshOutcome.JustReplaced again:
                return new RenewalOutcome.Renewed(TokensFor(account, session, again.Next));

            case RefreshOutcome.Reused:
                var ended = await sessions.EndByIdAsync(session.Id, now);
                await transaction.CommitAsync();
                await TellGatewayAsync(ended);
                return new RenewalOutcome.ReuseDetected(session.Id, session.UserId);

            default:
                return new RenewalOutcome.Refused();
        }
    }

    /// <summary>
    /// Ends the session a refresh token belongs to and, when given, the session named by an access token.
    /// Signing out twice, or with a token nobody knows, does nothing.
    /// </summary>
    public async Task SignOutAsync(string? rawRefreshToken, Guid? sessionId)
    {
        if (RefreshToken.Parse(rawRefreshToken) is { } token)
        {
            await EndAsync(now => sessions.EndByTokenAsync(token, now));
        }

        if (sessionId is { } named)
        {
            await EndAsync(now => sessions.EndByIdAsync(named, now));
        }
    }

    /// <summary>
    /// Whether a validly signed access token still counts: the account exists, its password has not changed
    /// since (the security stamp) and the session is open. Asked for every request that carries one.
    /// </summary>
    public async Task<bool> AcceptsAsync(Guid userId, string? securityStamp, Guid sessionId)
    {
        var account = await accounts.FindAsync(userId);
        return account is not null
            && account.SecurityStamp == securityStamp
            && await sessions.IsOpenAsync(sessionId, userId, Now);
    }

    /// <summary>
    /// Marks ended sessions for the gateway. Call it after the commit. When Redis is away the mark stays owed
    /// until <see cref="MarkOwedAsync"/> gets it through.
    /// </summary>
    public Task TellGatewayAsync(IReadOnlyCollection<Guid> endedSessions) => gateway.MarkSessionsEndedAsync(endedSessions);

    /// <summary>
    /// Writes the marks that are still owed and forgets those that Redis has taken, or that no token can need any
    /// more; keeping them from then on is up to Redis. Marking a session twice does nothing, so replicas may run
    /// this at once. Returns how many it wrote.
    /// </summary>
    public async Task<int> MarkOwedAsync()
    {
        var owed = await sessions.ListOwedMarksAsync(OwedMarksBatchSize);
        if (owed.Count == 0)
        {
            return 0;
        }

        var now = Now;
        var needed = owed.Where(ended => ended.NeedsMark(now, gateway.EndedMarkLifetime)).Select(ended => ended.SessionId).ToArray();
        var written = needed.Length == 0 || await gateway.MarkSessionsEndedAsync(needed);
        var done = written ? owed.Select(ended => ended.SessionId) : owed.Select(ended => ended.SessionId).Except(needed);
        await sessions.ForgetMarksAsync(done.ToArray());
        return written ? needed.Length : 0;
    }

    // Each session ends in a transaction of its own; two rows locked in one would invite a deadlock.
    private async Task EndAsync(Func<DateTime, Task<IReadOnlyList<Guid>>> end)
    {
        IReadOnlyList<Guid> ended;
        await using (var transaction = await transactions.BeginAsync())
        {
            ended = await end(Now);
            await transaction.CommitAsync();
        }

        await TellGatewayAsync(ended);
    }

    private SessionTokens TokensFor(Account account, UserSession session, RefreshToken? refreshToken) => new(
        UserId: account.Id,
        SessionId: session.Id,
        AccessToken: accessTokens.Issue(account, session.Id),
        AccessTokenLifetime: accessTokens.Lifetime,
        RefreshToken: refreshToken?.Value,
        SessionExpiresAt: session.ExpiresAt);
}
