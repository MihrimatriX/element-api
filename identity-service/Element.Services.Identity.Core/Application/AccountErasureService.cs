using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Core.Entities;

namespace Element.Services.Identity.Core.Application;

/// <summary>What asking to delete an account came to.</summary>
public enum DeleteAccountOutcome
{
    Deleted,

    /// <summary>It was already deleted, by another request.</summary>
    AccountGone,

    /// <summary>The confirmation phrase or the password is wrong.</summary>
    NotConfirmed,

    /// <summary>Too many wrong passwords in a row.</summary>
    LockedOut,

    /// <summary>The account could not be deleted and is unchanged.</summary>
    Failed,
}

/// <summary>
/// Deletes an account and tells the rest of the platform (ADR 0006). The wallet, the orders and the shipments
/// belong to other services; each deletes its own when it hears the event, and hears it a second time later,
/// for whatever an order in flight still wrote.
/// </summary>
public sealed class AccountErasureService(
    IAccounts accounts,
    IAccountPasswords passwords,
    AccountAccess access,
    IErasureRepository erasures,
    IDeletionAnnouncer announcer,
    ITransactions transactions,
    TimeProvider clock)
{
    /// <summary>Follow-ups announced per run; the rest wait for the next run.</summary>
    public const int FollowUpBatchSize = 50;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Deletes the account once the phrase and the password are right. Account, keys, sessions, progress, the
    /// erasure row and the announcement are one transaction: either the account is gone and the others will hear
    /// of it, or nothing happened.
    /// </summary>
    public async Task<DeleteAccountOutcome> DeleteAsync(Guid userId, string password, string typedConfirmation)
    {
        if (!AccountErasure.IsConfirmedBy(typedConfirmation))
        {
            return DeleteAccountOutcome.NotConfirmed;
        }

        await passwords.CompareAheadAsync(userId, password);
        await using var transaction = await transactions.BeginAsync();
        if (await accounts.LockAsync(userId) is null)
        {
            return DeleteAccountOutcome.AccountGone;
        }

        var check = await passwords.CheckAsync(userId, password);
        if (check is not PasswordCheck.Correct)
        {
            await transaction.CommitAsync();
            return check is PasswordCheck.LockedOut ? DeleteAccountOutcome.LockedOut : DeleteAccountOutcome.NotConfirmed;
        }

        var now = Now;
        var closed = await access.CutOffAsync(userId, now);
        var erasure = AccountErasure.For(userId, now);
        erasures.Add(erasure);
        await announcer.AnnounceAsync(erasure);
        if (!await accounts.DeleteAsync(userId))
        {
            return DeleteAccountOutcome.Failed;
        }

        await transaction.CommitAsync();
        await access.TellGatewayAsync(closed);
        return DeleteAccountOutcome.Deleted;
    }

    /// <summary>
    /// Announces every deletion older than <paramref name="after"/> a second time, and removes erasures that
    /// were finished <see cref="AccountErasure.KeptFor"/> ago. Returns how many were announced.
    /// </summary>
    public async Task<int> SendDueFollowUpsAsync(TimeSpan after, CancellationToken ct)
    {
        var now = Now;
        await using var transaction = await transactions.BeginAsync(ct);
        var due = await erasures.LockWithoutFollowUpAsync(now - after, FollowUpBatchSize, ct);
        foreach (var erasure in due)
        {
            await announcer.AnnounceAsync(erasure, ct);
            erasure.MarkFollowUpSent(now);
        }

        await erasures.PurgeAsync(now - AccountErasure.KeptFor, ct);
        await transaction.CommitAsync(ct);
        return due.Count;
    }
}
