using InventorySystem.InventoryService.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace InventorySystem.InventoryService.Data;

/// <summary>
/// DbContext của Inventory DB (PostgreSQL). Chỉ Inventory Service được truy cập CSDL này.
/// </summary>
public sealed class InventoryDbContext(DbContextOptions<InventoryDbContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();

    public DbSet<StockReservation> StockReservations => Set<StockReservation>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Product>(b =>
        {
            b.ToTable("Products", t =>
            {
                t.HasCheckConstraint("CK_Products_AvailableQuantity", "\"AvailableQuantity\" >= 0");
                t.HasCheckConstraint("CK_Products_ReservedQuantity", "\"ReservedQuantity\" >= 0");
            });

            b.HasKey(p => p.Id);
            b.Property(p => p.Id).HasMaxLength(32);
            b.Property(p => p.Sku).HasMaxLength(64).IsRequired();
            b.Property(p => p.Name).HasMaxLength(200).IsRequired();
            b.HasIndex(p => p.Sku).IsUnique();

            // Optimistic concurrency: Npgsql ánh xạ thuộc tính uint IsRowVersion sang cột hệ thống xmin.
            b.Property(p => p.Version).IsRowVersion();
        });

        modelBuilder.Entity<StockReservation>(b =>
        {
            b.ToTable("StockReservations", t =>
                t.HasCheckConstraint("CK_StockReservations_Quantity", "\"Quantity\" > 0"));

            b.HasKey(r => r.Id);
            b.Property(r => r.OrderId).HasMaxLength(64).IsRequired();
            b.Property(r => r.ProductId).HasMaxLength(32).IsRequired();
            b.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);

            b.HasIndex(r => new { r.OrderId, r.ProductId }).IsUnique();

            b.HasOne(r => r.Product)
                .WithMany(p => p.Reservations)
                .HasForeignKey(r => r.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
