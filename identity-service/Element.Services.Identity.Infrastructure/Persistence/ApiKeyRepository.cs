using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace Element.Services.Identity.Infrastructure.Persistence;

/// <summary>API keys in the <c>ApiKeys</c> table.</summary>
public sealed class ApiKeyRepository(IdentityAppDbContext database) : IApiKeyRepository
{
    /// <inheritdoc />
    public Task<int> CountActiveAsync(Guid userId) => ActiveOf(userId).CountAsync();

    /// <inheritdoc />
    public async Task<IReadOnlyList<ApiKey>> ListActiveAsync(Guid userId) => await ActiveOf(userId).ToListAsync();

    /// <inheritdoc />
    public Task<ApiKey?> FindAsync(Guid userId, Guid keyId) =>
        database.ApiKeys.FirstOrDefaultAsync(key => key.Id == keyId && key.UserId == userId);

    /// <inheritdoc />
    public void Add(ApiKey key) => database.ApiKeys.Add(key);

    /// <inheritdoc />
    public Task PruneRevokedAsync(Guid userId, int keep) => database.Database.ExecuteSqlInterpolatedAsync($"""
        DELETE FROM "ApiKeys" WHERE "Id" IN (
            SELECT "Id" FROM "ApiKeys" WHERE "UserId" = {userId} AND NOT "IsActive" ORDER BY "CreatedAt" DESC OFFSET {keep})
        """);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ApiKey>> ListAsync(Guid userId) =>
        await database.ApiKeys
            .AsNoTracking()
            .Where(key => key.UserId == userId)
            .OrderByDescending(key => key.CreatedAt)
            .ToListAsync();

    /// <inheritdoc />
    public Task<ApiKey?> FindActiveAsync(SecretHash keyHash) =>
        database.ApiKeys.AsNoTracking().FirstOrDefaultAsync(key => key.KeyHash == keyHash && key.IsActive);

    private IQueryable<ApiKey> ActiveOf(Guid userId) => database.ApiKeys.Where(key => key.UserId == userId && key.IsActive);
}
