using Element.Services.Identity.Core.Entities;
using Element.Services.Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Element.Services.Identity.Infrastructure.Services;

/// <summary>How long a web session lasts (configuration section <c>Session</c>).</summary>
public sealed class WebSessionOptions
{
    /// <summary>Days a session stays open without being renewed. A browser that comes back later signs in again.</summary>
    public double IdleDays { get; set; } = 14;

    /// <summary>Days after the sign-in at which the session ends however often it was renewed.</summary>
    public double LongestDays { get; set; } = 90;
}

/// <summary>
/// What a sign-in or a renewal hands to the caller. <see cref="RefreshToken"/> is null when the session was
/// left as it is: the browser already holds, or is about to receive, the current one.
/// </summary>
public sealed record SessionTokens(
    Guid UserId,
    Guid SessionId,
    string AccessToken,
    TimeSpan AccessTokenLifetime,
    string? RefreshToken,
    DateTime SessionExpiresAt);

/// <summary>
/// Web session use cases (ADR 0009): open at sign-in, renew with the refresh token, end. The only writer of
/// the UserSessions table (account deletion cascades separately). The rules themselves live on
/// <see cref="UserSession"/>. The gateway trusts an access token until it runs out, so every session that ends
/// early is also marked in its Redis.
/// </summary>
public class SessionService
{
    private readonly IdentityAppDbContext _context;
    private readonly TokenService _tokens;
    private readonly IGatewayKeyCache _gateway;
    private readonly TimeProvider _clock;
    private readonly WebSessionOptions _options;
    private readonly ILogger<SessionService> _logger;

    /// <summary>Creates the service on the identity database, the token service, the gateway's cache, the clock and the session lifetimes.</summary>
    public SessionService(
        IdentityAppDbContext context,
        TokenService tokens,
        IGatewayKeyCache gateway,
        TimeProvider clock,
        IOptions<WebSessionOptions> options,
        ILogger<SessionService> logger)
    {
        _context = context;
        _tokens = tokens;
        _gateway = gateway;
        _clock = clock;
        _options = options.Value;
        _logger = logger;
    }

    private TimeSpan IdleLifetime => TimeSpan.FromDays(_options.IdleDays);

    private TimeSpan LongestLifetime => TimeSpan.FromDays(_options.LongestDays);

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Opens a session for a user whose password was just checked. Sessions of the account that ran out are
    /// removed on the way, and when the account is at <see cref="UserSession.MaxOpenPerAccount"/> the ones
    /// used longest ago are ended to make room.
    /// </summary>
    public async Task<SessionTokens> StartAsync(ApplicationUser user)
    {
        var now = Now;
        await _context.UserSessions
            .Where(session => session.UserId == user.Id && session.ExpiresAt <= now)
            .ExecuteDeleteAsync();

        var crowdedOut = await _context.UserSessions
            .Where(session => session.UserId == user.Id)
            .OrderByDescending(session => session.RotatedAt)
            .Skip(UserSession.MaxOpenPerAccount - 1)
            .Select(session => session.Id)
            .ToListAsync();
        if (crowdedOut.Count > 0)
        {
            await _context.UserSessions.Where(session => crowdedOut.Contains(session.Id)).ExecuteDeleteAsync();
        }

        var (rawToken, opened) = UserSession.Start(user.Id, now, IdleLifetime, LongestLifetime);
        _context.UserSessions.Add(opened);
        await _context.SaveChangesAsync();
        await _gateway.MarkSessionsEndedAsync(crowdedOut);

        return TokensFor(user, opened, rawToken);
    }

    /// <summary>
    /// Trades a refresh token for a new access token and, normally, a new refresh token. Returns null when
    /// the token is unknown, its session ran out, or it was replaced longer ago than
    /// <see cref="UserSession.ReplacedTokenGrace"/>: that last case means the token was copied, so the session
    /// is ended and both the thief and the user have to sign in again.
    /// </summary>
    public async Task<SessionTokens?> RenewAsync(string? rawRefreshToken)
    {
        if (!UserSession.LooksLikeRawToken(rawRefreshToken))
        {
            return null;
        }

        var tokenHash = UserSession.Hash(rawRefreshToken!);
        var now = Now;
        await using var transaction = await _context.Database.BeginTransactionAsync();

        // The row lock makes two requests with the same token take turns: the second one sees the token
        // the first one left behind and is answered as a rerun, not as a second renewal.
        var session = (await _context.UserSessions
                .FromSqlInterpolated($"SELECT * FROM \"UserSessions\" WHERE \"TokenHash\" = {tokenHash} OR \"PreviousTokenHash\" = {tokenHash} FOR UPDATE")
                .ToListAsync())
            .FirstOrDefault();
        if (session is null || !session.IsOpen(now))
        {
            return null;
        }

        var user = await _context.Users.AsNoTracking().FirstOrDefaultAsync(account => account.Id == session.UserId);
        if (user is null)
        {
            return null;
        }

        switch (session.StandingOf(tokenHash, now))
        {
            case RefreshTokenStanding.Current:
                var rawToken = session.Renew(now, IdleLifetime);
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
                return TokensFor(user, session, rawToken);

            case RefreshTokenStanding.JustReplaced:
                await transaction.CommitAsync();
                return TokensFor(user, session, refreshToken: null);

            default:
                _context.UserSessions.Remove(session);
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
                await _gateway.MarkSessionsEndedAsync([session.Id]);
                _logger.LogWarning(
                    "A replaced refresh token of session {SessionId} (account {UserId}) was presented again; the session was ended",
                    session.Id, session.UserId);
                return null;
        }
    }

    /// <summary>
    /// Ends the session a refresh token belongs to and, when given, the session named by an access token.
    /// Signing out twice, or with a token nobody knows, does nothing.
    /// </summary>
    public async Task EndAsync(string? rawRefreshToken, Guid? sessionId)
    {
        var ended = new List<Guid>();
        if (UserSession.LooksLikeRawToken(rawRefreshToken))
        {
            var tokenHash = UserSession.Hash(rawRefreshToken!);
            ended.AddRange(await _context.Database
                .SqlQuery<Guid>($"DELETE FROM \"UserSessions\" WHERE \"TokenHash\" = {tokenHash} OR \"PreviousTokenHash\" = {tokenHash} RETURNING \"Id\" AS \"Value\"")
                .ToListAsync());
        }

        if (sessionId is { } namedSession && !ended.Contains(namedSession))
        {
            ended.AddRange(await _context.Database
                .SqlQuery<Guid>($"DELETE FROM \"UserSessions\" WHERE \"Id\" = {namedSession} RETURNING \"Id\" AS \"Value\"")
                .ToListAsync());
        }

        await _gateway.MarkSessionsEndedAsync(ended);
    }

    /// <summary>
    /// Ends every session of the user with one DELETE and returns their ids. Joins the caller's transaction,
    /// so a password change and the sign-out everywhere commit or roll back together. The caller tells the
    /// gateway with <see cref="MarkEndedAsync"/> once that transaction is committed.
    /// </summary>
    public Task<List<Guid>> EndAllAsync(Guid userId)
    {
        return _context.Database
            .SqlQuery<Guid>($"DELETE FROM \"UserSessions\" WHERE \"UserId\" = {userId} RETURNING \"Id\" AS \"Value\"")
            .ToListAsync();
    }

    /// <summary>Marks sessions that <see cref="EndAllAsync"/> ended in the gateway's Redis. Call it after the commit.</summary>
    public Task MarkEndedAsync(IReadOnlyCollection<Guid> sessionIds) => _gateway.MarkSessionsEndedAsync(sessionIds);

    /// <summary>True while the session exists, belongs to the user and has not run out. Checked for every access token.</summary>
    public Task<bool> IsOpenAsync(Guid sessionId, Guid userId)
    {
        var now = Now;
        return _context.UserSessions
            .AsNoTracking()
            .AnyAsync(session => session.Id == sessionId && session.UserId == userId && session.ExpiresAt > now);
    }

    private SessionTokens TokensFor(ApplicationUser user, UserSession session, string? refreshToken) => new(
        UserId: user.Id,
        SessionId: session.Id,
        AccessToken: _tokens.GenerateJwtToken(user, session.Id),
        AccessTokenLifetime: _tokens.AccessTokenLifetime,
        RefreshToken: refreshToken,
        SessionExpiresAt: session.ExpiresAt);
}
