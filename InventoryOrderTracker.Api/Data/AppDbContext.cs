using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using InventoryOrderTracker.Api.Models;

namespace InventoryOrderTracker.Api.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Product> Products => Set<Product>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<StatusHistory> StatusHistories => Set<StatusHistory>();
    public DbSet<ImportBatch> ImportBatches => Set<ImportBatch>();
    public DbSet<OrderAttachment> OrderAttachments => Set<OrderAttachment>();

    /// <summary>Result rows of dbo.usp_ProductDemandReport; query with FromSql only.</summary>
    public DbSet<ProductDemandRow> ProductDemand => Set<ProductDemandRow>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // datetime2 stores no time zone, so values come back as DateTimeKind.Unspecified and
        // serialize without a "Z". Everything is written as UTC, so mark it UTC on the way out.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
    }

    private class UtcDateTimeConverter : ValueConverter<DateTime, DateTime>
    {
        public UtcDateTimeConverter()
            : base(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc)) { }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Product
        modelBuilder.Entity<Product>(entity =>
        {
            entity.HasIndex(p => p.Sku).IsUnique();
            entity.Property(p => p.Name).IsRequired().HasMaxLength(200);
            entity.Property(p => p.Sku).IsRequired().HasMaxLength(50);
        });

        // Order
        modelBuilder.Entity<Order>(entity =>
        {
            entity.Property(o => o.CustomerName).IsRequired().HasMaxLength(200);
            entity.Property(o => o.Status)
                .HasConversion<string>()
                .HasMaxLength(20);

            // Serves the orders list filtered by status, newest first (GET /api/orders?status=):
            // a seek on Status, rows already in CreatedAt order, and the listed columns
            // included so the Orders table itself is never touched.
            entity.HasIndex(o => new { o.Status, o.CreatedAt })
                .IsDescending(false, true)
                .IncludeProperties(o => new { o.CustomerName, o.UpdatedAt });

            entity.HasMany(o => o.Items)
                .WithOne(i => i.Order)
                .HasForeignKey(i => i.OrderId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(o => o.StatusHistory)
                .WithOne(h => h.Order)
                .HasForeignKey(h => h.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // OrderItem
        modelBuilder.Entity<OrderItem>(entity =>
        {
            entity.HasOne(i => i.Product)
                .WithMany()
                .HasForeignKey(i => i.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // StatusHistory
        modelBuilder.Entity<StatusHistory>(entity =>
        {
            entity.Property(h => h.OldStatus)
                .HasConversion<string>()
                .HasMaxLength(20);
            entity.Property(h => h.NewStatus)
                .HasConversion<string>()
                .HasMaxLength(20);
            entity.Property(h => h.Note).HasMaxLength(500);
        });

        // ImportBatch
        modelBuilder.Entity<ImportBatch>(entity =>
        {
            entity.Property(b => b.FileName).IsRequired().HasMaxLength(260);
            entity.Property(b => b.BlobPrefix).IsRequired().HasMaxLength(100);
            entity.Property(b => b.UploadedBy).IsRequired().HasMaxLength(200);
        });

        // OrderAttachment
        modelBuilder.Entity<OrderAttachment>(entity =>
        {
            entity.Property(a => a.FileName).IsRequired().HasMaxLength(200);
            entity.Property(a => a.ContentType).IsRequired().HasMaxLength(100);
            entity.Property(a => a.BlobName).IsRequired().HasMaxLength(200);
            entity.Property(a => a.UploadedBy).IsRequired().HasMaxLength(200);

            entity.HasOne(a => a.Order)
                .WithMany()
                .HasForeignKey(a => a.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Stored procedure result: no table or view behind it.
        modelBuilder.Entity<ProductDemandRow>(entity =>
        {
            entity.HasNoKey().ToView(null);
            entity.Property(r => r.DaysOfCover).HasPrecision(9, 1);
        });

        // Seed data
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        modelBuilder.Entity<Product>().HasData(
            new Product { Id = 1, Name = "Amoxicillin 500mg", Sku = "AMX-500", QuantityOnHand = 250, ReorderThreshold = 50, CreatedAt = now, UpdatedAt = now },
            new Product { Id = 2, Name = "Lisinopril 10mg", Sku = "LIS-010", QuantityOnHand = 180, ReorderThreshold = 40, CreatedAt = now, UpdatedAt = now },
            new Product { Id = 3, Name = "Metformin 850mg", Sku = "MET-850", QuantityOnHand = 300, ReorderThreshold = 60, CreatedAt = now, UpdatedAt = now },
            new Product { Id = 4, Name = "Omeprazole 20mg", Sku = "OMP-020", QuantityOnHand = 15, ReorderThreshold = 30, CreatedAt = now, UpdatedAt = now },
            new Product { Id = 5, Name = "Atorvastatin 40mg", Sku = "ATV-040", QuantityOnHand = 120, ReorderThreshold = 25, CreatedAt = now, UpdatedAt = now },
            new Product { Id = 6, Name = "Sertraline 50mg", Sku = "SRT-050", QuantityOnHand = 90, ReorderThreshold = 20, CreatedAt = now, UpdatedAt = now },
            new Product { Id = 7, Name = "Ibuprofen 200mg", Sku = "IBU-200", QuantityOnHand = 500, ReorderThreshold = 100, CreatedAt = now, UpdatedAt = now },
            new Product { Id = 8, Name = "Azithromycin 250mg", Sku = "AZT-250", QuantityOnHand = 8, ReorderThreshold = 20, CreatedAt = now, UpdatedAt = now }
        );
    }
}
