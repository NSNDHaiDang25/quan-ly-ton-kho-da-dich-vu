using InventorySystem.OrderService.Correlation;
using InventorySystem.OrderService.Data;
using InventorySystem.OrderService.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace InventorySystem.OrderService.Services;

/// <summary>
/// Worker chạy nền, định kỳ xử lý lại:
/// - Đơn Failed đã đến hạn thử lại (NextRetryAt &lt;= hiện tại).
/// - Đơn Pending bị bỏ dở quá lâu (ví dụ Order Service dừng đột ngột giữa lúc xử lý).
/// Mỗi lần xử lý lại một đơn dùng Correlation ID riêng dạng "worker-...".
/// </summary>
public sealed class OrderRecoveryWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<OrderProcessingOptions> options,
    TimeProvider time,
    ILogger<OrderRecoveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(options.Value.RecoveryIntervalSeconds);
        logger.LogInformation("Worker xử lý lại đơn hàng chạy mỗi {Interval} giây", interval.TotalSeconds);

        using var timer = new PeriodicTimer(interval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await RecoverDueOrdersAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Order DB tạm lỗi: ghi log và chờ chu kỳ sau, không để worker dừng hẳn.
                logger.LogError(ex, "Lỗi khi quét đơn hàng cần xử lý lại");
            }
        }
    }

    private async Task RecoverDueOrdersAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var staleBefore = now.AddSeconds(-options.Value.StalePendingSeconds);

        List<Guid> dueIds;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
            dueIds = await db.Orders
                .AsNoTracking()
                .Where(o => (o.Status == OrderStatus.Failed && o.NextRetryAt != null && o.NextRetryAt <= now)
                    || (o.Status == OrderStatus.Pending && o.UpdatedAt < staleBefore))
                .OrderBy(o => o.CreatedAt)
                .Select(o => o.Id)
                .Take(options.Value.RecoveryBatchSize)
                .ToListAsync(ct);
        }

        if (dueIds.Count > 0)
        {
            logger.LogInformation("Worker: {Count} đơn cần xử lý lại", dueIds.Count);
        }

        foreach (var id in dueIds)
        {
            ct.ThrowIfCancellationRequested();

            // Mỗi lần xử lý lại một đơn có Correlation ID riêng (không có request HTTP nào mang sẵn mã),
            // được ghi vào log và gửi sang Inventory qua gRPC metadata như request thường.
            var correlationId = CorrelationId.New("worker");
            using var current = CorrelationId.Use(correlationId);
            using var correlationScope = CorrelationId.BeginScope(logger, correlationId);

            // Mỗi đơn một scope (DbContext riêng) để lỗi của một đơn không ảnh hưởng đơn khác.
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
            var processor = scope.ServiceProvider.GetRequiredService<OrderProcessor>();

            var order = await db.Orders.Include(o => o.Items).FirstOrDefaultAsync(o => o.Id == id, ct);
            if (order is null || order.Status is OrderStatus.Confirmed or OrderStatus.Rejected)
            {
                continue;
            }

            using var logScope = OrderProcessor.BeginOrderScope(logger, order.Id);
            try
            {
                logger.LogInformation("Worker: xử lý lại đơn {OrderId} ({Status}, đã thử {Attempts} lần)",
                    order.Id, order.Status, order.ProcessingAttempts);
                await processor.ProcessAsync(order);
            }
            catch (DbUpdateConcurrencyException)
            {
                logger.LogInformation("Worker: đơn {OrderId} vừa được cập nhật bởi luồng khác, bỏ qua", id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Worker: lỗi khi xử lý lại đơn {OrderId}", id);
            }
        }
    }
}
