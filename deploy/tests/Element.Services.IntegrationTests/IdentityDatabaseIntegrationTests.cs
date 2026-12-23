using System.Net;
using System.Security.Cryptography;
using System.Text;
using Element.Services.Identity.Infrastructure.Persistence;
using Element.Services.IntegrationTests.Infrastructure;
using Element.Shared.Extensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Element.Services.IntegrationTests;

/// <summary>
/// The identity database on its own: it refuses rows the domain would never write, a database from before the
/// last migration keeps working with the rows it has, and the migrations describe the model that is running.
/// </summary>
[Trait("Category", "Integration")]
public sealed class IdentityDatabaseIntegrationTests(IntegrationTestContainers containers) : IClassFixture<IntegrationTestContainers>
{
    private const string PreviousMigration = "20261130185343_AddUserSessions";

    [Theory]
    [InlineData("CK_ApiKeys_RateLimitTps", """INSERT INTO "ApiKeys" ("Id", "UserId", "KeyHash", "Description", "MaskedKey", "CreatedAt", "IsActive", "RateLimitTps") VALUES (gen_random_uuid(), @p, repeat('a', 64), 'd', 'm', now(), true, 11)""")]
    [InlineData("CK_ApiKeys_KeyHash", """INSERT INTO "ApiKeys" ("Id", "UserId", "KeyHash", "Description", "MaskedKey", "CreatedAt", "IsActive", "RateLimitTps") VALUES (gen_random_uuid(), @p, 'ele_live_a_raw_key', 'd', 'm', now(), true, 10)""")]
    [InlineData("CK_UserSessions_TokenHash", """INSERT INTO "UserSessions" ("Id", "UserId", "TokenHash", "CreatedAt", "RotatedAt", "ExpiresAt", "LatestEndAt") VALUES (gen_random_uuid(), @p, 'ele_rt_a_raw_token', now(), now(), now(), now())""")]
    [InlineData("CK_UserSessions_ExpiresAt", """INSERT INTO "UserSessions" ("Id", "UserId", "TokenHash", "CreatedAt", "RotatedAt", "ExpiresAt", "LatestEndAt") VALUES (gen_random_uuid(), @p, repeat('b', 64), now(), now(), now() + interval '1 day', now())""")]
    [InlineData("CK_WebhookSubscriptions_Url", """INSERT INTO "WebhookSubscriptions" ("Id", "UserId", "Url", "Secret", "Events", "CreatedAt", "IsActive") VALUES (gen_random_uuid(), @p, 'http://example.test', 's', 'price.updated', now(), true)""")]
    [InlineData("CK_WebhookSubscriptions_Secret", """INSERT INTO "WebhookSubscriptions" ("Id", "UserId", "Url", "Secret", "Events", "CreatedAt", "IsActive") VALUES (gen_random_uuid(), @p, 'https://example.test', ' ', 'price.updated', now(), true)""")]
    [InlineData("CK_WebhookSubscriptions_Events", """INSERT INTO "WebhookSubscriptions" ("Id", "UserId", "Url", "Secret", "Events", "CreatedAt", "IsActive") VALUES (gen_random_uuid(), @p, 'https://example.test', 's', '', now(), true)""")]
    [InlineData("CK_AccountErasures_FollowUpSentAt", """INSERT INTO "AccountErasures" ("UserId", "DeletedAt", "FollowUpSentAt") VALUES (@p, now(), now() - interval '1 hour')""")]
    [InlineData("FK_UserSessions_AspNetUsers_UserId", """INSERT INTO "UserSessions" ("Id", "UserId", "TokenHash", "CreatedAt", "RotatedAt", "ExpiresAt", "LatestEndAt") VALUES (@p, gen_random_uuid(), repeat('c', 64), now(), now(), now(), now())""")]
    public async Task ARowTheDomainWouldNeverWrite_IsRefusedByTheDatabaseToo(string constraint, string insert)
    {
        await using var app = new IdentityApp(containers);
        var (_, userId) = await app.RegisterAsync();
        await using var connection = await app.OpenConnectionAsync();

        var refusal = await Assert.ThrowsAsync<PostgresException>(() => IdentityApp.ExecuteAsync(connection, insert, ("p", userId)));

        Assert.Equal(constraint, refusal.ConstraintName);
    }

    [Fact]
    public async Task ADatabaseFromBefore_IsUpgradedInPlace_AndItsKeysAndSessionsGoOnWorking()
    {
        const string database = "element_identity_before_families";
        const string rawKey = "ele_live_0123456789abcdef0123456789abcdef";
        const string refreshToken = "ele_rt_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        var user = new ApplicationUser { Id = Guid.NewGuid(), Email = "early@test.local", FirstName = "Early", LastName = "User" };
        await using (var before = DatabaseAt(database))
        {
            await before.GetService<IMigrator>().MigrateAsync(PreviousMigration);
            await StoreAccountAsync(before, user);
            await before.Database.ExecuteSqlAsync($"""
                INSERT INTO "ApiKeys" ("Id", "UserId", "KeyHash", "Description", "MaskedKey", "CreatedAt", "IsActive", "RateLimitTps")
                VALUES (gen_random_uuid(), {user.Id}, {Sha256(rawKey)}, 'from when 50 requests a second were allowed', 'ele_live_0123...cdef', now(), true, 50)
                """);
            await before.Database.ExecuteSqlAsync($"""
                INSERT INTO "UserSessions" ("Id", "UserId", "TokenHash", "CreatedAt", "RotatedAt", "ExpiresAt", "LatestEndAt")
                VALUES (gen_random_uuid(), {user.Id}, {Sha256(refreshToken)}, now(), now(), now() + interval '14 days', now() + interval '90 days')
                """);
        }

        // Starting the service applies the migration.
        await using var app = new IdentityApp(containers, database: database);

        // The browser that was signed in stays signed in, and its session has a family from now on.
        var renewed = await app.RefreshAsync(refreshToken);
        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
        Assert.Equal(1L, await app.ScalarAsync<long>("SELECT count(*) FROM \"UserSessions\" WHERE \"UserId\" = @p AND \"FamilyHash\" IS NOT NULL", user.Id));

        // The old key breaks a rule that did not exist then; it can still be listed and revoked.
        var (accessToken, _) = await app.TokensAsync(user.Email);
        var keyId = await app.ScalarAsync<Guid>("SELECT \"Id\" FROM \"ApiKeys\" WHERE \"UserId\" = @p", user.Id);
        Assert.Equal(HttpStatusCode.OK, (await app.SendAsync(HttpMethod.Delete, $"/api/v1/api-keys/{keyId}", accessToken)).StatusCode);
        Assert.False(await app.ScalarAsync<bool>("SELECT \"IsActive\" FROM \"ApiKeys\" WHERE \"Id\" = @p", keyId));
    }

    /// <summary>
    /// A request gives a statement up after seconds. The same limit on a migration would cut it off and start it
    /// again for ever, once a table is large enough.
    /// </summary>
    [Fact]
    public async Task AMigration_MayTakeLongerThanARequestWaits()
    {
        const string database = "slow_migration";
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddDbContext<SlowDbContext>(options => options.UseNpgsql(
            $"{IntegrationTestSettings.BuildPostgresConnection(containers, database)};Command Timeout=1"));
        await using var app = builder.Build();

        await app.ApplyDatabaseAsync<SlowDbContext>(database).WaitAsync(TimeSpan.FromSeconds(20));

        await using var scope = app.Services.CreateAsyncScope();
        var migrated = await scope.ServiceProvider.GetRequiredService<SlowDbContext>().Database.GetAppliedMigrationsAsync();
        Assert.Equal([SlowMigration.Id], migrated);
    }

    private sealed class SlowDbContext(DbContextOptions<SlowDbContext> options) : DbContext(options);

    [DbContext(typeof(SlowDbContext))]
    [Migration(Id)]
    private sealed class SlowMigration : Migration
    {
        public const string Id = "20260101000000_Slow";

        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("SELECT pg_sleep(2)");
    }

    [Fact]
    public async Task TheMigrations_DescribeTheModelThatIsRunning()
    {
        await using var app = new IdentityApp(containers);
        await using var scope = app.Services.CreateAsyncScope();

        Assert.False(scope.ServiceProvider.GetRequiredService<IdentityAppDbContext>().Database.HasPendingModelChanges());
    }

    private IdentityAppDbContext DatabaseAt(string database) => new(new DbContextOptionsBuilder<IdentityAppDbContext>()
        .UseNpgsql(IntegrationTestSettings.BuildPostgresConnection(containers, database)).Options);

    private static async Task StoreAccountAsync(IdentityAppDbContext database, ApplicationUser user)
    {
        user.UserName = user.Email;
        user.NormalizedEmail = user.NormalizedUserName = user.Email!.ToUpperInvariant();
        user.SecurityStamp = Guid.NewGuid().ToString();
        user.LockoutEnabled = true;
        user.PasswordHash = new PasswordHasher<ApplicationUser>().HashPassword(user, IdentityApp.Password);
        database.Users.Add(user);
        await database.SaveChangesAsync();
    }

    private static string Sha256(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
}
