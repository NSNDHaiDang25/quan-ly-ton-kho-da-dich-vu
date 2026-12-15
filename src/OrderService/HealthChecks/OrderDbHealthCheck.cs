using InventorySystem.OrderService.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace InventorySystem.OrderService.HealthChecks;

/// <summary>
/// Kiểm tra kết nối Order DB, trả kết quả trong tối đa HealthChecks:TimeoutSeconds kể cả khi PostgreSQL treo.
/// Huỷ một lệnh đang chạy trên kết nối đã treo có thể mất thêm nhiều giây (driver còn phải gửi yêu cầu huỷ tới server),
/// nên phép kiểm tra chạy trong scope riêng: hết hạn thì báo lỗi ngay, phần đang dở tự kết thúc và tự giải phóng DbContext.
/// </summary>
public sealed class OrderDbHealthCheck(IServiceScopeFactory scopeFactory) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var timeout = context.Registration.Timeout;
        try
        {
            return await CanConnectAsync(timeout).WaitAsync(timeout, cancellationToken)
                ? HealthCheckResult.Healthy("Đã kết nối Order DB")
                : new HealthCheckResult(context.Registration.FailureStatus, "Không kết nối được Order DB");
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            return new HealthCheckResult(context.Registration.FailureStatus,
                $"Order DB không phản hồi trong {timeout.TotalSeconds:0.#} giây");
        }
    }

    private async Task<bool> CanConnectAsync(TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
        return await db.Database.CanConnectAsync(cts.Token);
    }
}
