using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace Element.Services.Identity.Infrastructure.Persistence;

/// <summary>
/// Web sessions in <c>UserSessions</c> and the marks still owed for ended ones in <c>EndedSessions</c>. A
/// session is ended by a DELETE that returns the ids it removed, so of two requests that end the same session
/// one gets its id and the other gets nothing.
/// </summary>
public sealed class SessionRepository(IdentityAppDbContext database) : ISessionRepository
{
    /// <inheritdoc />
    public void Add(UserSession session) => database.UserSessions.Add(session);

    /// <inheritdoc />
    public async Task<UserSession?> LockByTokenAsync(RefreshToken token)
    {
        var (hash, family) = (token.Hash.Value, token.FamilyHash.Value);
        var found = await database.UserSessions
            .FromSqlInterpolated($"""SELECT * FROM "UserSessions" WHERE "TokenHash" = {hash} OR "PreviousTokenHash" = {hash} OR "FamilyHash" = {family} FOR UPDATE""")
            .ToListAsync();
        return found.FirstOrDefault();
    }

    /// <inheritdoc />
    public Task<bool> IsOpenAsync(Guid sessionId, Guid userId, DateTime now) =>
        database.UserSessions.AnyAsync(session => session.Id == sessionId && session.UserId == userId && session.ExpiresAt > now);

    /// <inheritdoc />
    public Task RemoveExpiredAsync(Guid userId, DateTime now) =>
        database.UserSessions.Where(session => session.UserId == userId && session.ExpiresAt <= now).ExecuteDeleteAsync();

    /// <inheritdoc />
    public Task<IReadOnlyList<Guid>> EndLongestUnusedAsync(Guid userId, int keep, DateTime now) => EndAsync(now, $"""
        DELETE FROM "UserSessions" WHERE "Id" IN (
            SELECT "Id" FROM "UserSessions" WHERE "UserId" = {userId} ORDER BY "RotatedAt" DESC OFFSET {keep})
        RETURNING "Id" AS "Value"
        """);

    /// <inheritdoc />
    public Task<IReadOnlyList<Guid>> EndByTokenAsync(RefreshToken token, DateTime now)
    {
        var (hash, family) = (token.Hash.Value, token.FamilyHash.Value);
        return EndAsync(now, $"""DELETE FROM "UserSessions" WHERE "TokenHash" = {hash} OR "PreviousTokenHash" = {hash} OR "FamilyHash" = {family} RETURNING "Id" AS "Value" """);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<Guid>> EndByIdAsync(Guid sessionId, DateTime now) =>
        EndAsync(now, $"""DELETE FROM "UserSessions" WHERE "Id" = {sessionId} RETURNING "Id" AS "Value" """);

    /// <inheritdoc />
    public Task<IReadOnlyList<Guid>> EndAllAsync(Guid userId, DateTime now) =>
        EndAsync(now, $"""DELETE FROM "UserSessions" WHERE "UserId" = {userId} RETURNING "Id" AS "Value" """);

    /// <inheritdoc />
    public async Task<IReadOnlyList<EndedSession>> ListOwedMarksAsync(int limit) =>
        await database.EndedSessions.AsNoTracking().OrderBy(ended => ended.EndedAt).Take(limit).ToListAsync();

    /// <inheritdoc />
    public Task ForgetMarksAsync(IReadOnlyCollection<Guid> sessionIds) =>
        database.EndedSessions.Where(ended => sessionIds.Contains(ended.SessionId)).ExecuteDeleteAsync();

    private async Task<IReadOnlyList<Guid>> EndAsync(DateTime now, FormattableString deleteReturningIds)
    {
        var ended = await database.Database.SqlQuery<Guid>(deleteReturningIds).ToListAsync();
        database.EndedSessions.AddRange(ended.Select(sessionId => EndedSession.At(sessionId, now)));
        return ended;
    }
}
