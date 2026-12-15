using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace InventorySystem.InventoryService.HealthChecks;

/// <summary>Ghi kết quả health check ra JSON. Không đưa ngoại lệ hay chuỗi kết nối vào response.</summary>
public static class HealthResponseWriter
{
    private const string ServiceName = "inventory-service";

    /// <summary>Dùng cho /health/live và /health/ready: trạng thái chung và từng thành phần được kiểm tra.</summary>
    public static Task WriteReportAsync(HttpContext context, HealthReport report)
        => context.Response.WriteAsJsonAsync(
            new
            {
                service = ServiceName,
                status = report.Status.ToString(),
                checks = report.Entries.Select(e => new
                {
                    name = e.Key,
                    status = e.Value.Status.ToString(),
                    description = e.Value.Description,
                    durationMs = Math.Round(e.Value.Duration.TotalMilliseconds, 1),
                }),
                time = DateTimeOffset.UtcNow,
            },
            context.RequestAborted);

    /// <summary>Dùng cho /health: giữ nguyên dạng JSON có từ tuần 2 (service, status, database, time).</summary>
    public static Task WriteSummaryAsync(HttpContext context, HealthReport report)
        => context.Response.WriteAsJsonAsync(
            new
            {
                service = ServiceName,
                status = report.Status.ToString(),
                database = report.Status == HealthStatus.Healthy ? "Connected" : "Unreachable",
                time = DateTimeOffset.UtcNow,
            },
            context.RequestAborted);
}
