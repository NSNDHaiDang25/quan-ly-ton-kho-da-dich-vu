using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace InventorySystem.InventoryService.HealthChecks;

/// <summary>
/// Đăng ký và khai báo endpoint health check của Inventory Service:
/// - /health/live: tiến trình còn chạy và xử lý được HTTP, không kiểm tra phụ thuộc.
/// - /health/ready: sẵn sàng phục vụ, tức là kết nối được Inventory DB (503 khi không kết nối được).
/// - /health: dạng JSON cũ, giữ lại cho các nơi đang dùng.
/// - gRPC grpc.health.v1.Health (giao thức health check chuẩn của gRPC): Order Service gọi để biết Inventory
///   có sẵn sàng không; SERVING/NOT_SERVING theo cùng kiểm tra với /health/ready.
/// </summary>
public static class HealthCheckExtensions
{
    public const string DatabaseCheck = "inventory-db";

    public static IServiceCollection AddInventoryHealthChecks(this IServiceCollection services, IConfiguration configuration)
    {
        var timeoutSeconds = configuration.GetValue("HealthChecks:TimeoutSeconds", 3.0);
        if (!(timeoutSeconds > 0))
        {
            throw new InvalidOperationException("HealthChecks:TimeoutSeconds phải lớn hơn 0");
        }

        services.AddHealthChecks().AddCheck<InventoryDbHealthCheck>(
            DatabaseCheck,
            failureStatus: HealthStatus.Unhealthy,
            tags: [],
            timeout: TimeSpan.FromSeconds(timeoutSeconds));
        services.AddGrpcHealthChecks();
        return services;
    }

    public static void MapInventoryHealthChecks(this IEndpointRouteBuilder app)
    {
        app.MapHealthChecks("/health/live", new HealthCheckOptions
        {
            Predicate = _ => false,
            ResponseWriter = HealthResponseWriter.WriteReportAsync,
        });
        app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            ResponseWriter = HealthResponseWriter.WriteReportAsync,
        });
        app.MapHealthChecks("/health", new HealthCheckOptions
        {
            Predicate = check => check.Name == DatabaseCheck,
            ResponseWriter = HealthResponseWriter.WriteSummaryAsync,
        });
        app.MapGrpcHealthChecksService();
    }
}
