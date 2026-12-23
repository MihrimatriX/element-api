using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Core.Entities;

namespace Element.Services.Identity.Core.Application;

/// <summary>What asking for a new API key came to.</summary>
public abstract record IssueKeyOutcome
{
    private IssueKeyOutcome()
    {
    }

    /// <summary>The key was stored. <paramref name="RawKey"/> exists only here: show it now, it cannot be read back.</summary>
    public sealed record Issued(string RawKey, ApiKey Key) : IssueKeyOutcome
    {
        /// <summary>Only the masked key, so the raw one cannot end up in a log line.</summary>
        public override string ToString() => $"Issued {{ Key = {Key.MaskedKey} }}";
    }

    /// <summary>The account is gone or its password changed after the access token was issued.</summary>
    public sealed record StaleSession : IssueKeyOutcome;

    /// <summary>The account already holds <see cref="ApiKey.MaxActivePerAccount"/> active keys.</summary>
    public sealed record LimitReached : IssueKeyOutcome;
}

/// <summary>
/// Issues, lists, revokes and validates API keys. The rules of a single key are on <see cref="ApiKey"/>; what
/// spans several keys (the cap, the kept history) is decided here under the account lock.
/// </summary>
public sealed class ApiKeyService(
    IApiKeyRepository keys,
    IAccounts accounts,
    IGatewayKeyCache gateway,
    ITransactions transactions,
    TimeProvider clock)
{
    /// <summary>
    /// Issues a key, and removes revoked keys beyond the newest <see cref="ApiKey.MaxRevokedKept"/>. The stamp
    /// is compared again under the lock: a password change that finished while this request waited must not be
    /// followed by a new key for the old session.
    /// </summary>
    public async Task<IssueKeyOutcome> IssueAsync(Guid userId, string? sessionSecurityStamp, string description, int rateLimitTps)
    {
        await using var transaction = await transactions.BeginAsync();
        var account = await accounts.LockAsync(userId);
        if (account is null || account.SecurityStamp != sessionSecurityStamp)
        {
            return new IssueKeyOutcome.StaleSession();
        }

        if (!ApiKey.CanIssueAnother(await keys.CountActiveAsync(userId)))
        {
            return new IssueKeyOutcome.LimitReached();
        }

        await keys.PruneRevokedAsync(userId, keep: ApiKey.MaxRevokedKept);
        var (rawKey, key) = ApiKey.Issue(userId, description, rateLimitTps, clock.GetUtcNow().UtcDateTime);
        keys.Add(key);
        await transaction.CommitAsync();
        return new IssueKeyOutcome.Issued(rawKey, key);
    }

    /// <summary>The user's keys, revoked ones included, newest first.</summary>
    public Task<IReadOnlyList<ApiKey>> ListAsync(Guid userId) => keys.ListAsync(userId);

    /// <summary>Revokes a key of the user; false when the user has no key with that id.</summary>
    public async Task<bool> RevokeAsync(Guid userId, Guid keyId)
    {
        await using var transaction = await transactions.BeginAsync();
        var key = await accounts.LockAsync(userId) is null ? null : await keys.FindAsync(userId, keyId);
        if (key is null)
        {
            return false;
        }

        key.Revoke();
        await transaction.CommitAsync();
        await gateway.MarkRevokedAsync([key.KeyHash]);
        return true;
    }

    /// <summary>
    /// The active key a raw value belongs to, or null. Reads the database every time; the gateway asks only for
    /// a key it has not confirmed in the last 30 seconds.
    /// </summary>
    public async Task<ApiKey?> ValidateAsync(string? rawKey) =>
        string.IsNullOrWhiteSpace(rawKey) ? null : await keys.FindActiveAsync(SecretHash.Of(rawKey));
}
