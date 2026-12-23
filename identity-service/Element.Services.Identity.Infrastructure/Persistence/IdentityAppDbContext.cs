using Element.Services.Identity.Core.Entities;
using MassTransit;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Element.Services.Identity.Infrastructure.Persistence;

/// <summary>
/// EF Core context of the identity database: the ASP.NET Identity tables, API keys, web sessions, the marks owed
/// for ended ones, webhook subscriptions, account erasures and the MassTransit outbox that carries <c>UserDeletedEvent</c>.
/// </summary>
public class IdentityAppDbContext : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>
{
    private const string Sha256Hex = "'^[0-9a-f]{64}$'";

    /// <summary>Creates the context with the options registered in Program.cs (PostgreSQL).</summary>
    public IdentityAppDbContext(DbContextOptions<IdentityAppDbContext> options) : base(options)
    {
    }

    /// <summary>Issued API keys (hashes only).</summary>
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();

    /// <summary>Open web sessions (refresh token hashes only).</summary>
    public DbSet<UserSession> UserSessions => Set<UserSession>();

    /// <summary>Sessions that ended early and whose mark the gateway may not have yet.</summary>
    public DbSet<EndedSession> EndedSessions => Set<EndedSession>();

    /// <summary>Webhook endpoints registered by users.</summary>
    public DbSet<WebhookSubscription> WebhookSubscriptions => Set<WebhookSubscription>();

    /// <summary>Deleted accounts whose deletion is announced to the other services.</summary>
    public DbSet<AccountErasure> AccountErasures => Set<AccountErasure>();

    /// <summary>A secret is stored as its hash; the type says so in the code, the column holds the hex characters.</summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder conventions)
    {
        base.ConfigureConventions(conventions);
        conventions.Properties<SecretHash>().HaveConversion<SecretHashConverter>();
    }

    /// <summary>
    /// Adds column limits, indexes, cascade deletes and check constraints for the custom tables on top of the
    /// Identity schema. The checks repeat rules of the domain for whoever writes to the database without it.
    /// </summary>
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<ApiKey>(entity =>
        {
            // Only for active keys: a row from before these rules existed can still be revoked.
            entity.ToTable(table =>
            {
                table.HasCheckConstraint("CK_ApiKeys_RateLimitTps",
                    $"NOT \"IsActive\" OR \"RateLimitTps\" BETWEEN {ApiKey.MinRateLimitTps} AND {ApiKey.MaxRateLimitTps}");
                table.HasCheckConstraint("CK_ApiKeys_KeyHash", $"NOT \"IsActive\" OR \"KeyHash\" ~ {Sha256Hex}");
            });
            entity.HasKey(e => e.Id);
            entity.Property(e => e.KeyHash).IsRequired().HasMaxLength(256);
            entity.Property(e => e.MaskedKey).IsRequired().HasMaxLength(50);
            entity.Property(e => e.Description).HasMaxLength(200);

            entity.HasIndex(e => e.KeyHash).IsUnique();

            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<UserSession>(entity =>
        {
            entity.ToTable(table =>
            {
                table.HasCheckConstraint("CK_UserSessions_TokenHash", $"\"TokenHash\" ~ {Sha256Hex}");
                table.HasCheckConstraint("CK_UserSessions_ExpiresAt", "\"ExpiresAt\" <= \"LatestEndAt\"");
            });
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.TokenHash).IsRequired().HasMaxLength(64);
            entity.Property(e => e.PreviousTokenHash).HasMaxLength(64);
            entity.Property(e => e.FamilyHash).HasMaxLength(64);

            // A renewal looks the session up by the token it was sent: the current one, the one before it, or
            // any older one through the family they share.
            entity.HasIndex(e => e.TokenHash).IsUnique();
            entity.HasIndex(e => e.PreviousTokenHash);
            entity.HasIndex(e => e.FamilyHash).IsUnique();
            entity.HasIndex(e => e.UserId);

            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<EndedSession>(entity =>
        {
            // No foreign key to the session or the account: both are gone when the row is written.
            entity.HasKey(e => e.SessionId);
            entity.Property(e => e.SessionId).ValueGeneratedNever();
        });

        builder.Entity<WebhookSubscription>(entity =>
        {
            entity.ToTable(table =>
            {
                table.HasCheckConstraint("CK_WebhookSubscriptions_Url", "\"Url\" ILIKE 'https://%'");
                table.HasCheckConstraint("CK_WebhookSubscriptions_Secret", "btrim(\"Secret\") <> ''");
                table.HasCheckConstraint("CK_WebhookSubscriptions_Events", "btrim(\"Events\") <> ''");
            });
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Url).IsRequired().HasMaxLength(2048);
            entity.Property(e => e.Secret).IsRequired().HasMaxLength(256);
            entity.Property(e => e.Events).IsRequired().HasMaxLength(256);

            entity.HasIndex(e => e.UserId);

            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<AccountErasure>(entity =>
        {
            entity.ToTable(table => table.HasCheckConstraint("CK_AccountErasures_FollowUpSentAt", "\"FollowUpSentAt\" >= \"DeletedAt\""));
            // No foreign key to the account: the row is written while the account is deleted and outlives it.
            entity.HasKey(e => e.UserId);
            entity.Property(e => e.UserId).ValueGeneratedNever();
            // The follow-up job reads the rows that still owe their second announcement, oldest first.
            entity.HasIndex(e => e.DeletedAt).HasFilter("\"FollowUpSentAt\" IS NULL");
        });

        // Transactional outbox (ADR 0003): the event is a row committed with the deletion and sent afterwards.
        // This service consumes nothing, so the inbox table stays empty; MassTransit's outbox needs it mapped.
        builder.AddInboxStateEntity();
        builder.AddOutboxMessageEntity();
        builder.AddOutboxStateEntity();
    }

    private sealed class SecretHashConverter() : ValueConverter<SecretHash, string>(hash => hash.Value, stored => SecretHash.FromStored(stored));
}
