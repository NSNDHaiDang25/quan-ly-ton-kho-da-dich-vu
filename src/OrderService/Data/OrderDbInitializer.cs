using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace InventorySystem.OrderService.Data;

/// <summary>
/// Áp dụng migration cho Order DB khi Order Service khởi động.
/// Có thử lại vì khi chạy cùng Docker Compose, PostgreSQL có thể chưa sẵn sàng nhận kết nối.
/// </summary>
public static class OrderDbInitializer
{
    private const int MaxAttempts = 10;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(3);

    public static async Task InitializeAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(OrderDbInitializer));

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.Database.MigrateAsync(ct);
                break;
            }
            catch (NpgsqlException ex) when (attempt < MaxAttempts)
            {
                logger.LogWarning("Chưa kết nối được Order DB (lần {Attempt}/{MaxAttempts}): {Message}. Thử lại sau {Delay} giây",
                    attempt, MaxAttempts, ex.Message, RetryDelay.TotalSeconds);
                await Task.Delay(RetryDelay, ct);
            }
        }

        logger.LogInformation("Đã áp dụng migration cho Order DB");
    }
}
