using Element.Services.Identity.Core.Entities;

namespace Element.Services.Identity.Core.Application.Ports;

/// <summary>
/// Stored API keys. A key that is loaded here and changed is written when the caller's transaction commits;
/// everyone who changes keys holds the account lock.
/// </summary>
public interface IApiKeyRepository
{
    Task<int> CountActiveAsync(Guid userId);

    /// <summary>The active keys of the account, for changing them.</summary>
    Task<IReadOnlyList<ApiKey>> ListActiveAsync(Guid userId);

    /// <summary>One key of the account, for changing it; null when the account has no such key.</summary>
    Task<ApiKey?> FindAsync(Guid userId, Guid keyId);

    void Add(ApiKey key);

    /// <summary>Deletes all revoked keys of the account except the newest <paramref name="keep"/>.</summary>
    Task PruneRevokedAsync(Guid userId, int keep);

    /// <summary>Every key of the account, newest first, for reading.</summary>
    Task<IReadOnlyList<ApiKey>> ListAsync(Guid userId);

    /// <summary>The active key with this hash, for reading.</summary>
    Task<ApiKey?> FindActiveAsync(SecretHash keyHash);
}
