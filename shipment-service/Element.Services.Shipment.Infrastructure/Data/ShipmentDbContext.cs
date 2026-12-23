using Element.Services.Shipment.Infrastructure.Entities;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Element.Services.Shipment.Infrastructure.Data;

/// <summary>
/// EF Core context for the shipment database: one row per shipped or failed order, plus MassTransit's
/// inbox/outbox tables that make the shipment and its saga reply commit together.
/// </summary>
public class ShipmentDbContext : DbContext
{
    /// <summary>Creates the context with options configured by the host (Npgsql in production, in-memory in tests).</summary>
    public ShipmentDbContext(DbContextOptions<ShipmentDbContext> options) : base(options) { }

    /// <summary>All shipment records, stored in the "Shipments" table.</summary>
    public DbSet<ShipmentRecord> Shipments => Set<ShipmentRecord>();

    /// <summary>
    /// Maps <see cref="ShipmentRecord"/> to the "Shipments" table. The CHECK constraints are not in the model:
    /// they are NOT VALID, which EF cannot express, and live in the migrations.
    /// </summary>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        var shipment = modelBuilder.Entity<ShipmentRecord>();
        shipment.HasKey(s => s.Id);
        // One shipment per order: the database, not a read-then-insert, decides concurrent duplicates.
        shipment.HasIndex(s => s.OrderId).IsUnique();
        // One shipment per tracking number: a number that was drawn twice fails here and the retry draws another.
        shipment.HasIndex(s => s.TrackingNumber).IsUnique();
        shipment.ToTable("Shipments");

        // MassTransit transactional outbox/inbox (tables InboxState, OutboxMessage, OutboxState).
        // The inbox row needs a concurrency token that PostgreSQL really changes. MassTransit's own RowVersion
        // is a bytea that stays NULL here, so a redelivery overlapping the first delivery was not noticed and
        // both ran the consumer. xmin is the row's system version: the stale copy now fails and is retried.
        modelBuilder.AddInboxStateEntity(inbox =>
        {
            if (Database.IsNpgsql())
            {
                inbox.Property<uint>("xmin").IsRowVersion();
            }
        });
        modelBuilder.AddOutboxMessageEntity();
        modelBuilder.AddOutboxStateEntity();
    }
}
