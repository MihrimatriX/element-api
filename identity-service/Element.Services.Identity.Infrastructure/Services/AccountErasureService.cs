using Element.Services.Identity.Core.Entities;
using Element.Services.Identity.Infrastructure.Persistence;
using Element.Shared.Events;
using MassTransit;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Element.Services.Identity.Infrastructure.Services;

/// <summary>
/// Account deletion as the rest of the platform hears about it: the delete and its <see cref="UserDeletedEvent"/>
/// are one database write (the event goes through the outbox), and the event is announced a second time later
/// for whatever an order in flight still wrote. The wallet, the orders and the shipments are other services'
/// data; each deletes its own when it hears the event.
/// </summary>
public class AccountErasureService
{
    /// <summary>Follow-ups queued per run; the rest wait for the next run.</summary>
    private const int FollowUpBatchSize = 50;

    private readonly IdentityAppDbContext _context;
    private readonly UserManager<ApplicationUser> _users;
    private readonly IPublishEndpoint _publish;
    private readonly TimeProvider _clock;

    /// <summary>Creates the service on the identity database, the user manager, the outbox publisher and the clock.</summary>
    public AccountErasureService(
        IdentityAppDbContext context,
        UserManager<ApplicationUser> users,
        IPublishEndpoint publish,
        TimeProvider clock)
    {
        _context = context;
        _users = users;
        _publish = publish;
        _clock = clock;
    }

    /// <summary>
    /// Deletes the account (keys, webhooks and progress cascade) and queues its first announcement. The erasure
    /// row and the outbox message are saved by the same write that removes the account: either the account is
    /// gone and the event will be sent, or nothing happened.
    /// </summary>
    public async Task<IdentityResult> DeleteAsync(ApplicationUser user)
    {
        var erasure = AccountErasure.For(user.Id, _clock.GetUtcNow().UtcDateTime);
        _context.AccountErasures.Add(erasure);
        await _publish.Publish(new UserDeletedEvent(erasure.UserId, erasure.DeletedAt));

        var result = await _users.DeleteAsync(user);
        if (!result.Succeeded)
        {
            // The account is still there, so its announcement must not ride along with a later save.
            _context.ChangeTracker.Clear();
        }

        return result;
    }

    /// <summary>
    /// Queues the second announcement of every deletion older than <paramref name="after"/> that has not had
    /// one, and removes erasures that were finished <see cref="AccountErasure.KeptFor"/> ago. Returns how many
    /// were queued. Two replicas running this at once can announce a deletion twice; the consumers do not mind.
    /// </summary>
    public async Task<int> SendDueFollowUpsAsync(TimeSpan after, CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var dueBefore = now - after;
        var due = await _context.AccountErasures
            .Where(erasure => erasure.FollowUpSentAt == null && erasure.DeletedAt <= dueBefore)
            .OrderBy(erasure => erasure.DeletedAt)
            .Take(FollowUpBatchSize)
            .ToListAsync(ct);

        foreach (var erasure in due)
        {
            await _publish.Publish(new UserDeletedEvent(erasure.UserId, erasure.DeletedAt), ct);
            erasure.MarkFollowUpSent(now);
        }

        if (due.Count > 0)
        {
            await _context.SaveChangesAsync(ct);
        }

        var finishedBefore = now - AccountErasure.KeptFor;
        await _context.AccountErasures
            .Where(erasure => erasure.FollowUpSentAt != null && erasure.FollowUpSentAt < finishedBefore)
            .ExecuteDeleteAsync(ct);

        return due.Count;
    }
}
