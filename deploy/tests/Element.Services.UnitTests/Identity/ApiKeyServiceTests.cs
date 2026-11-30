using Element.Services.Identity.Core.Entities;
using Element.Services.Identity.Infrastructure.Persistence;
using Element.Services.Identity.Infrastructure.Services;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Element.Services.UnitTests.Identity;

/// <summary>
/// Lookup and revocation on the in-memory provider, and what a revocation tells the gateway's key cache.
/// IssueKeyAsync locks the account row (FOR UPDATE), so it is covered against real PostgreSQL in
/// LearningIntegrationTests (20-key cap under concurrency, revoked-history pruning). The cache itself, with
/// the real gateway and Redis, is covered in GatewayApiKeyIntegrationTests.
/// </summary>
public class ApiKeyServiceTests
{
    private static (ApiKeyService Service, IdentityAppDbContext Db) CreateSut() => CreateSut(new RecordingGatewayKeyCache());

    private static (ApiKeyService Service, IdentityAppDbContext Db) CreateSut(IGatewayKeyCache gatewayKeys)
    {
        var options = new DbContextOptionsBuilder<IdentityAppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var db = new IdentityAppDbContext(options);

        return (new ApiKeyService(db, gatewayKeys), db);
    }

    /// <summary>Stands in for the gateway's Redis: keeps the key hashes it was told are revoked.</summary>
    private sealed class RecordingGatewayKeyCache : IGatewayKeyCache
    {
        public List<string> Revoked { get; } = [];

        public Task MarkRevokedAsync(IReadOnlyCollection<string> keyHashes)
        {
            Revoked.AddRange(keyHashes);
            return Task.CompletedTask;
        }

        public Task MarkSessionsEndedAsync(IReadOnlyCollection<Guid> sessionIds) => Task.CompletedTask;
    }

    private static async Task<(string RawKey, ApiKey Key)> StoreKeyAsync(IdentityAppDbContext db, Guid userId, DateTime? createdAt = null)
    {
        var issued = ApiKey.Issue(userId, "test", 10, createdAt ?? DateTime.UtcNow);
        db.ApiKeys.Add(issued.Key);
        await db.SaveChangesAsync();
        return issued;
    }

    [Fact]
    public async Task ValidateKeyAsync_ReturnsKey_WhenActiveInDatabase()
    {
        var (service, db) = CreateSut();
        var userId = Guid.NewGuid();
        var (rawKey, _) = await StoreKeyAsync(db, userId);

        var validated = await service.ValidateKeyAsync(rawKey);

        validated.Should().NotBeNull();
        validated!.UserId.Should().Be(userId);
        validated.IsActive.Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ele_live_ffffffffffffffffffffffffffffffff")]
    public async Task ValidateKeyAsync_ReturnsNull_ForBlankOrUnknownKey(string rawKey)
    {
        var (service, db) = CreateSut();
        await StoreKeyAsync(db, Guid.NewGuid());

        (await service.ValidateKeyAsync(rawKey)).Should().BeNull();
    }

    [Fact]
    public async Task RevokeKeyAsync_ReturnsFalse_WhenKeyNotOwned()
    {
        var (service, db) = CreateSut();
        var (_, key) = await StoreKeyAsync(db, Guid.NewGuid());

        var result = await service.RevokeKeyAsync(Guid.NewGuid(), key.Id);

        result.Should().BeFalse();
        (await db.ApiKeys.FindAsync(key.Id))!.IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task RevokeKeyAsync_DeactivatesKey_ForOwner()
    {
        var (service, db) = CreateSut();
        var userId = Guid.NewGuid();
        var (_, key) = await StoreKeyAsync(db, userId);

        var revoked = await service.RevokeKeyAsync(userId, key.Id);

        revoked.Should().BeTrue();
        (await db.ApiKeys.FindAsync(key.Id))!.IsActive.Should().BeFalse();
    }

    [Fact]
    public async Task RevokeKeyAsync_MarksTheKeyInTheGatewaysCache_AndNothingWhenTheKeyIsNotTheCallers()
    {
        var gatewayKeys = new RecordingGatewayKeyCache();
        var (service, db) = CreateSut(gatewayKeys);
        var userId = Guid.NewGuid();
        var (rawKey, key) = await StoreKeyAsync(db, userId);
        var (_, kept) = await StoreKeyAsync(db, userId);

        await service.RevokeKeyAsync(Guid.NewGuid(), key.Id);
        gatewayKeys.Revoked.Should().BeEmpty();

        await service.RevokeKeyAsync(userId, key.Id);

        // The gateway looks the key up by the same hash, so this is the entry it reads.
        gatewayKeys.Revoked.Should().Equal(ApiKey.Hash(rawKey));
        gatewayKeys.Revoked.Should().NotContain(kept.KeyHash);
    }

    [Fact]
    public async Task MarkRevokedKeysAsync_MarksEveryRevokedKeyOfTheUser_AndNoActiveOrForeignKey()
    {
        var gatewayKeys = new RecordingGatewayKeyCache();
        var (service, db) = CreateSut(gatewayKeys);
        var userId = Guid.NewGuid();
        var (_, first) = await StoreKeyAsync(db, userId);
        var (_, second) = await StoreKeyAsync(db, userId);
        var (_, stillActive) = await StoreKeyAsync(db, userId);
        var (_, someoneElses) = await StoreKeyAsync(db, Guid.NewGuid());
        // What RevokeAllAsync leaves behind (its set-based UPDATE does not run on the in-memory provider).
        first.Revoke();
        second.Revoke();
        someoneElses.Revoke();
        await db.SaveChangesAsync();

        await service.MarkRevokedKeysAsync(userId);

        gatewayKeys.Revoked.Should().BeEquivalentTo([first.KeyHash, second.KeyHash]);
        gatewayKeys.Revoked.Should().NotContain([stillActive.KeyHash, someoneElses.KeyHash]);
    }

    [Fact]
    public async Task ValidateKeyAsync_ReturnsNull_WhenKeyRevoked()
    {
        var (service, db) = CreateSut();
        var userId = Guid.NewGuid();
        var (rawKey, key) = await StoreKeyAsync(db, userId);

        await service.RevokeKeyAsync(userId, key.Id);
        var validated = await service.ValidateKeyAsync(rawKey);

        validated.Should().BeNull();
    }

    [Fact]
    public async Task ListAsync_ReturnsOnlyTheUsersKeys_NewestFirst_WithoutHashes()
    {
        var (service, db) = CreateSut();
        var userId = Guid.NewGuid();
        var (_, older) = await StoreKeyAsync(db, userId, DateTime.UtcNow.AddMinutes(-5));
        var (_, newer) = await StoreKeyAsync(db, userId);
        await StoreKeyAsync(db, Guid.NewGuid());

        var keys = await service.ListAsync(userId);

        keys.Select(key => key.Id).Should().Equal(newer.Id, older.Id);
        keys[0].MaskedKey.Should().Be(newer.MaskedKey);
    }
}
