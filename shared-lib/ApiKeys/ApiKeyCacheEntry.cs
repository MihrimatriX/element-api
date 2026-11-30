using System.Globalization;

namespace Element.Shared.ApiKeys;

/// <summary>
/// What Redis holds about an API key, addressed by the SHA-256 of the raw key. The gateway writes the owner
/// and the rate limit once identity-service has confirmed the key, so it does not have to ask on every
/// request. identity-service writes <see cref="Revoked"/> over it the moment the key stops being valid.
/// Both services read this one definition; a second copy that drifted would leave revoked keys working.
/// </summary>
public static class ApiKeyCacheEntry
{
    /// <summary>The value identity-service writes for a key that was revoked or whose account is gone.</summary>
    public const string Revoked = "revoked";

    private const string RedisKeyPrefix = "apikey:";
    private const string ActivePrefix = "active:";

    /// <summary>
    /// How long the gateway trusts a confirmed key before it asks identity-service again. Also the longest a
    /// revoked key can keep working when the revoked mark could not be written.
    /// </summary>
    public static readonly TimeSpan ActiveFor = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long a revoked mark stays. A confirmed entry is only written where nothing is stored, so while the
    /// mark is there a validation that was already under way cannot put the key back. Five minutes is far
    /// longer than any such validation takes; after that identity-service itself answers that the key is gone.
    /// </summary>
    public static readonly TimeSpan RevokedFor = TimeSpan.FromMinutes(5);

    /// <summary>The Redis key of the entry for the API key with this hash.</summary>
    public static string RedisKey(string keyHash) => RedisKeyPrefix + keyHash;

    /// <summary>The value the gateway stores for a confirmed key.</summary>
    public static string Active(Guid userId, int rateLimitTps) =>
        string.Create(CultureInfo.InvariantCulture, $"{ActivePrefix}{userId:D}:{rateLimitTps}");

    /// <summary>Reads a value written by <see cref="Active"/>. False for a revoked mark, nothing, or anything else.</summary>
    public static bool TryReadActive(string? entry, out Guid userId, out int rateLimitTps)
    {
        userId = Guid.Empty;
        rateLimitTps = 0;
        if (entry is null || !entry.StartsWith(ActivePrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var fields = entry[ActivePrefix.Length..].Split(':');
        if (fields.Length == 2
            && Guid.TryParseExact(fields[0], "D", out var owner)
            && owner != Guid.Empty
            && int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var limit)
            && limit > 0)
        {
            userId = owner;
            rateLimitTps = limit;
            return true;
        }

        // A half-read entry must not hand the caller an owner.
        return false;
    }
}
