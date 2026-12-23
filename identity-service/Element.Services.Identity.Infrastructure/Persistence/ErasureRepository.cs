using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Core.Entities;
using Element.Shared.Events;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Element.Services.Identity.Infrastructure.Persistence;

/// <summary>Account erasures in the <c>AccountErasures</c> table.</summary>
public sealed class ErasureRepository(IdentityAppDbContext database) : IErasureRepository
{
    /// <inheritdoc />
    public void Add(AccountErasure erasure) => database.AccountErasures.Add(erasure);

    /// <inheritdoc />
    public async Task<IReadOnlyList<AccountErasure>> LockWithoutFollowUpAsync(DateTime deletedBefore, int limit, CancellationToken ct) =>
        await database.AccountErasures
            .FromSqlInterpolated($"""
                SELECT * FROM "AccountErasures" WHERE "FollowUpSentAt" IS NULL AND "DeletedAt" <= {deletedBefore}
                ORDER BY "DeletedAt" LIMIT {limit} FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(ct);

    /// <inheritdoc />
    public Task PurgeAsync(DateTime followedUpBefore, CancellationToken ct) =>
        database.AccountErasures.Where(erasure => erasure.FollowUpSentAt < followedUpBefore).ExecuteDeleteAsync(ct);
}

/// <summary>
/// Publishes <see cref="UserDeletedEvent"/> through MassTransit's bus outbox (ADR 0003): the message is a row
/// of the same transaction, and a delivery service sends it to RabbitMQ after the commit.
/// </summary>
public sealed class OutboxDeletionAnnouncer(IPublishEndpoint outbox) : IDeletionAnnouncer
{
    /// <inheritdoc />
    public Task AnnounceAsync(AccountErasure erasure, CancellationToken ct = default) =>
        outbox.Publish(new UserDeletedEvent(erasure.UserId, erasure.DeletedAt), ct);
}
