using Element.Services.Identity.Core.Entities;

namespace Element.Services.Identity.Core.Application.Ports;

/// <summary>Deleted accounts whose deletion is announced to the other services (ADR 0006).</summary>
public interface IErasureRepository
{
    void Add(AccountErasure erasure);

    /// <summary>
    /// Erasures from up to <paramref name="deletedBefore"/> that still owe their follow-up, oldest first, locked
    /// until the caller's transaction ends. Those another replica is working on are left out, so each follow-up
    /// is announced by one of them.
    /// </summary>
    Task<IReadOnlyList<AccountErasure>> LockWithoutFollowUpAsync(DateTime deletedBefore, int limit, CancellationToken ct);

    /// <summary>Removes erasures whose follow-up was sent before <paramref name="followedUpBefore"/>.</summary>
    Task PurgeAsync(DateTime followedUpBefore, CancellationToken ct);
}

/// <summary>Tells the rest of the platform that an account is gone (the integration event <c>UserDeletedEvent</c>).</summary>
public interface IDeletionAnnouncer
{
    /// <summary>
    /// Queues the announcement in the caller's transaction (the outbox): it is sent once that commits, also when
    /// the broker is away at that moment, and never when it does not.
    /// </summary>
    Task AnnounceAsync(AccountErasure erasure, CancellationToken ct = default);
}
