using Element.Services.Identity.Core.Entities;
using MassTransit;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Element.Services.Identity.Infrastructure.Persistence;

/// <summary>
/// EF Core context of the identity database: the ASP.NET Identity tables, API keys, web sessions, webhook
/// subscriptions, account erasures and the MassTransit outbox that carries <c>UserDeletedEvent</c>.
/// </summary>
public class IdentityAppDbContext : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>
{
    /// <summary>Creates the context with the options registered in Program.cs (PostgreSQL).</summary>
    public IdentityAppDbContext(DbContextOptions<IdentityAppDbContext> options) : base(options)
    {
    }

    /// <summary>Issued API keys (hashes only).</summary>
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();

    /// <summary>Open web sessions (refresh token hashes only).</summary>
    public DbSet<UserSession> UserSessions => Set<UserSession>();

    /// <summary>Webhook endpoints registered by users.</summary>
    public DbSet<WebhookSubscription> WebhookSubscriptions => Set<WebhookSubscription>();

    /// <summary>Deleted accounts whose deletion is announced to the other services.</summary>
    public DbSet<AccountErasure> AccountErasures => Set<AccountErasure>();

    /// <summary>Adds column limits, indexes and cascade deletes for the custom tables on top of the Identity schema.</summary>
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<ApiKey>(entity =>
        {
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
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.TokenHash).IsRequired().HasMaxLength(64);
            entity.Property(e => e.PreviousTokenHash).HasMaxLength(64);

            // A renewal looks the session up by the token it was sent: the current one or the one before it.
            entity.HasIndex(e => e.TokenHash).IsUnique();
            entity.HasIndex(e => e.PreviousTokenHash);
            entity.HasIndex(e => e.UserId);

            entity.HasOne<ApplicationUser>()
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<WebhookSubscription>(entity =>
        {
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
}
