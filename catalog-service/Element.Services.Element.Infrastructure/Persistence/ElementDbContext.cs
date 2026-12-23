using Element.Services.Element.Core.Entities;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace Element.Services.Element.Infrastructure.Persistence;

/// <summary>
/// EF Core context of the catalogue database (element_market_db): elements, price history, categories and trade
/// markers. The mapping below and the rows of <see cref="ElementSeed"/> are mirrored by the migrations, so any change
/// needs a new migration.
/// </summary>
public class ElementDbContext : DbContext
{
    public ElementDbContext(DbContextOptions<ElementDbContext> options) : base(options)
    {
    }

    public DbSet<ChemicalElement> ChemicalElements => Set<ChemicalElement>();
    public DbSet<ElementPriceHistory> PriceHistories => Set<ElementPriceHistory>();
    public DbSet<ElementCategory> Categories => Set<ElementCategory>();
    public DbSet<TradeMarker> TradeMarkers => Set<TradeMarker>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<ChemicalElement>(entity =>
        {
            entity.HasKey(e => e.Id);
            // The seed also contains predicted element 119; the filter keeps the public catalogue at 118.
            entity.HasQueryFilter(e => e.AtomicNumber >= 1 && e.AtomicNumber <= 118);
            entity.HasIndex(e => e.Symbol).IsUnique();
            entity.Property(e => e.Symbol).IsRequired().HasMaxLength(10);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
            entity.Property(e => e.NameTr).HasMaxLength(100);
            entity.Property(e => e.Category).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Phase).IsRequired().HasMaxLength(50);
            entity.Property(e => e.Color).HasMaxLength(50);
            entity.Property(e => e.Block).HasMaxLength(2);
            entity.Property(e => e.Appearance).HasMaxLength(300);
            entity.Property(e => e.Uses).HasMaxLength(300);
            entity.Property(e => e.Summary).HasMaxLength(600);
            entity.Property(e => e.ImageUrl).HasMaxLength(500);
            entity.Property(e => e.SellerName).HasMaxLength(120);
            entity.Property(e => e.Badge).HasMaxLength(40);
            entity.Property(e => e.DiscoveredBy).HasMaxLength(200);
            entity.Property(e => e.ElectronConfiguration).HasMaxLength(100);
            entity.Property(e => e.Electronegativity).HasColumnType("numeric(18,4)");
            entity.Property(e => e.Rating).HasColumnType("numeric(18,2)");

            entity.Property(e => e.AtomicMass).HasColumnType("numeric(18,4)");
            entity.Property(e => e.Density).HasColumnType("numeric(18,4)");
            entity.Property(e => e.MeltingPoint).HasColumnType("numeric(18,4)");
            entity.Property(e => e.BoilingPoint).HasColumnType("numeric(18,4)");
            entity.Property(e => e.PricePerGram).HasColumnType("numeric(18,4)");
            entity.Property(e => e.StockWeightGrams).HasColumnType("numeric(18,4)");
            entity.Property(e => e.ReservedWeightGrams).HasColumnType("numeric(18,4)");
            entity.Property(e => e.MarketDepthGrams).HasColumnType("numeric(18,4)");
            entity.Property(e => e.StockVersion);
        });

        modelBuilder.Entity<ElementPriceHistory>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.ElementSymbol);
            entity.Property(e => e.ElementSymbol).IsRequired().HasMaxLength(10);
            entity.Property(e => e.Price).HasColumnType("numeric(18,4)");
        });

        modelBuilder.Entity<ElementCategory>(entity =>
        {
            entity.HasKey(c => c.Id);
            entity.HasIndex(c => c.Slug).IsUnique();
            entity.Property(c => c.Name).IsRequired().HasMaxLength(100);
            entity.Property(c => c.Slug).IsRequired().HasMaxLength(100);
            entity.Property(c => c.Description).HasMaxLength(500);
        });

        modelBuilder.Entity<TradeMarker>(entity =>
        {
            entity.ToTable("StockReservations");
            entity.HasKey(r => r.OrderId);
            entity.Property(r => r.ElementSymbol).IsRequired().HasMaxLength(10);
            entity.Property(r => r.Quantity).HasColumnType("numeric(18,4)");
            entity.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
        });

        // MassTransit transactional outbox/inbox: published events and processed message ids are rows
        // written in the same transaction as the price change (tables: InboxState, OutboxMessage, OutboxState).
        // The inbox row needs a concurrency token that PostgreSQL really changes. MassTransit's own RowVersion
        // is a bytea that stays NULL here, so a redelivery overlapping the first delivery was not noticed and
        // both ran the consumer (one sale could move the price twice). xmin is the row's system version: the
        // stale copy now fails and is retried.
        modelBuilder.AddInboxStateEntity(inbox =>
        {
            if (Database.IsNpgsql())
            {
                inbox.Property<uint>("xmin").IsRowVersion();
            }
        });
        modelBuilder.AddOutboxMessageEntity();
        modelBuilder.AddOutboxStateEntity();

        modelBuilder.Entity<ElementCategory>().HasData(ElementSeed.Categories);
        modelBuilder.Entity<ChemicalElement>().HasData(ElementSeed.Elements);
    }
}
