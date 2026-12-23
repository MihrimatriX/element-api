using Element.Services.Identity.Core.Entities;

namespace Element.Services.Identity.Core.Application.Ports;

/// <summary>
/// Open web sessions, and the marks the gateway is still owed for ended ones. The <c>End…</c> methods delete
/// the sessions, record an <see cref="EndedSession"/> for each in the caller's transaction and return the ids of
/// those that were really there.
/// </summary>
public interface ISessionRepository
{
    void Add(UserSession session);

    /// <summary>
    /// The session a refresh token belongs to, locked until the caller's transaction ends, also when the token
    /// was replaced long ago. Null when no open session ever had it.
    /// </summary>
    Task<UserSession?> LockByTokenAsync(RefreshToken token);

    /// <summary>True while the session exists, belongs to the account and has not run out.</summary>
    Task<bool> IsOpenAsync(Guid sessionId, Guid userId, DateTime now);

    /// <summary>Removes sessions of the account that ran out on their own; the gateway need not hear of them.</summary>
    Task RemoveExpiredAsync(Guid userId, DateTime now);

    /// <summary>Ends all sessions of the account except the <paramref name="keep"/> renewed most recently.</summary>
    Task<IReadOnlyList<Guid>> EndLongestUnusedAsync(Guid userId, int keep, DateTime now);

    Task<IReadOnlyList<Guid>> EndByTokenAsync(RefreshToken token, DateTime now);

    Task<IReadOnlyList<Guid>> EndByIdAsync(Guid sessionId, DateTime now);

    Task<IReadOnlyList<Guid>> EndAllAsync(Guid userId, DateTime now);

    /// <summary>Ended sessions whose mark is not known to have reached the gateway, oldest first.</summary>
    Task<IReadOnlyList<EndedSession>> ListOwedMarksAsync(int limit);

    /// <summary>Forgets ended sessions whose mark was written or is no longer needed.</summary>
    Task ForgetMarksAsync(IReadOnlyCollection<Guid> sessionIds);
}
