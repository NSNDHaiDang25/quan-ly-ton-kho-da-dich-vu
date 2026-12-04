using InventorySystem.InventoryService.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace InventorySystem.InventoryService.Data;

/// <summary>
/// Áp dụng migration và seed dữ liệu mẫu khi Inventory Service khởi động.
/// Có thử lại vì khi chạy cùng Docker Compose, PostgreSQL có thể chưa sẵn sàng nhận kết nối.
/// </summary>
public static class InventoryDbInitializer
{
    private const int MaxAttempts = 10;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(3);

    public static async Task InitializeAsync(IServiceProvider services, bool seedSampleData, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(InventoryDbInitializer));

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.Database.MigrateAsync(ct);
                break;
            }
            catch (NpgsqlException ex) when (attempt < MaxAttempts)
            {
                logger.LogWarning("Chưa kết nối được Inventory DB (lần {Attempt}/{MaxAttempts}): {Message}. Thử lại sau {Delay} giây",
                    attempt, MaxAttempts, ex.Message, RetryDelay.TotalSeconds);
                await Task.Delay(RetryDelay, ct);
            }
        }

        logger.LogInformation("Đã áp dụng migration cho Inventory DB");

        if (!seedSampleData)
        {
            return;
        }

        if (await db.Products.AnyAsync(ct))
        {
            logger.LogInformation("Inventory DB đã có dữ liệu, bỏ qua bước seed");
            return;
        }

        var now = DateTimeOffset.UtcNow;
        db.Products.AddRange(SeedProducts.Items.Select(p => new Product
        {
            Id = p.Id,
            Sku = p.Sku,
            Name = p.Name,
            AvailableQuantity = p.AvailableQuantity,
            ReservedQuantity = p.ReservedQuantity,
            UpdatedAt = now,
        }));
        await db.SaveChangesAsync(ct);

        logger.LogInformation("Đã seed {Count} sản phẩm mẫu vào Inventory DB", SeedProducts.Items.Count);
    }
}
