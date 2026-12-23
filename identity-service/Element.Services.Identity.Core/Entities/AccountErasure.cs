namespace Element.Services.Identity.Core.Entities;

/// <summary>
/// A deleted account whose deletion the other services are told about: once with the delete itself, and once
/// more later (the follow-up), because an order that was still in flight can open a shipment after the first
/// announcement (ADR 0006). The row holds the id of the deleted account and two times, nothing that identifies
/// a person, and is removed <see cref="KeptFor"/> after the follow-up.
/// </summary>
public class AccountErasure
{
    /// <summary>The user has to type this phrase to confirm that the account should really be deleted.</summary>
    private const string ConfirmationPhrase = "HESABIMI SİL";

    /// <summary>How long a finished erasure stays in the table (a record that the deletion was announced).</summary>
    public static readonly TimeSpan KeptFor = TimeSpan.FromDays(30);

    // EF Core materialises rows through this constructor.
    private AccountErasure()
    {
    }

    /// <summary>Id the deleted account had.</summary>
    public Guid UserId { get; private set; }

    public DateTime DeletedAt { get; private set; }

    /// <summary>When the second announcement was queued; null while it is still owed.</summary>
    public DateTime? FollowUpSentAt { get; private set; }

    /// <summary>
    /// The erasure of the account <paramref name="userId"/>, deleted at <paramref name="deletedAt"/> (UTC).
    /// The time is cut to the microsecond, which is what the database keeps, so the announcement made from
    /// this object and the follow-up made from the stored row carry the same value.
    /// </summary>
    public static AccountErasure For(Guid userId, DateTime deletedAt) =>
        new() { UserId = userId, DeletedAt = new DateTime(deletedAt.Ticks - deletedAt.Ticks % TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc) };

    /// <summary>True when the user typed the confirmation phrase, letter for letter.</summary>
    public static bool IsConfirmedBy(string typed) => string.Equals(typed, ConfirmationPhrase, StringComparison.Ordinal);

    /// <summary>Records that the follow-up was queued at <paramref name="now"/>.</summary>
    public void MarkFollowUpSent(DateTime now) => FollowUpSentAt = now;
}
