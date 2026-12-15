using Grpc.Health.V1;
using InventorySystem.OrderService.Correlation;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace InventorySystem.OrderService.HealthChecks;

/// <summary>
/// Đăng ký và khai báo endpoint health check của Order Service:
/// - /health/live: tiến trình còn chạy và xử lý được HTTP, không kiểm tra phụ thuộc.
/// - /health/ready: kiểm tra Order DB và Inventory Service (gRPC).
///   Mất Order DB: Unhealthy, HTTP 503, vì không lưu hay tra cứu được đơn.
///   Mất Inventory: Degraded, vẫn HTTP 200, vì Order API vẫn nhận đơn (Failed, worker tự thử lại) và tra cứu đơn.
/// - /health: dạng JSON cũ (chỉ Order DB), Client và script đang dùng.
/// </summary>
public static class HealthCheckExtensions
{
    public const string DatabaseCheck = "order-db";
    public const string InventoryCheck = "inventory-service";

    public static IServiceCollection AddOrderHealthChecks(
        this IServiceCollection services, IConfiguration configuration, Uri inventoryAddress)
    {
        var timeoutSeconds = configuration.GetValue("HealthChecks:TimeoutSeconds", 3.0);
        if (!(timeoutSeconds > 0))
        {
            throw new InvalidOperationException("HealthChecks:TimeoutSeconds phải lớn hơn 0");
        }

        var timeout = TimeSpan.FromSeconds(timeoutSeconds);

        services
            .AddGrpcClient<Health.HealthClient>(o => o.Address = inventoryAddress)
            .AddInterceptor<CorrelationIdClientInterceptor>();
        services.AddHealthChecks()
            .AddCheck<OrderDbHealthCheck>(
                DatabaseCheck, failureStatus: HealthStatus.Unhealthy, tags: [], timeout: timeout)
            .AddCheck<InventoryServiceHealthCheck>(
                InventoryCheck, failureStatus: HealthStatus.Degraded, tags: [], timeout: timeout);
        return services;
    }

    public static void MapOrderHealthChecks(this IEndpointRouteBuilder app)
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
    }
}
