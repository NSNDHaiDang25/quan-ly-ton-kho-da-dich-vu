using InventorySystem.OrderService.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace InventorySystem.OrderService.Data;

/// <summary>
/// DbContext của Order DB (PostgreSQL). Chỉ Order Service được truy cập CSDL này.
/// </summary>
public sealed class OrderDbContext(DbContextOptions<OrderDbContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();

    public DbSet<OrderItem> OrderItems => Set<OrderItem>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Order>(b =>
        {
            b.ToTable("Orders");

            b.HasKey(o => o.Id);
            b.Property(o => o.CustomerName).HasMaxLength(200).IsRequired();
            b.Property(o => o.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(o => o.StatusReason).HasMaxLength(1000);
            b.Property(o => o.ReservationId).HasMaxLength(64);

            b.Property(o => o.Version).IsRowVersion();

            b.HasIndex(o => new { o.Status, o.NextRetryAt });
            b.HasIndex(o => o.CreatedAt);

            b.HasMany(o => o.Items)
                .WithOne(i => i.Order)
                .HasForeignKey(i => i.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<OrderItem>(b =>
        {
            b.ToTable("OrderItems", t =>
                t.HasCheckConstraint("CK_OrderItems_Quantity", "\"Quantity\" > 0"));

            b.HasKey(i => i.Id);
            b.Property(i => i.ProductId).HasMaxLength(32).IsRequired();

            b.HasIndex(i => new { i.OrderId, i.ProductId }).IsUnique();
        });
    }
}
