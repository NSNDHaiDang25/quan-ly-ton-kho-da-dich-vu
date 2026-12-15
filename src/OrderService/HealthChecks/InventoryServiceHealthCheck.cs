using Grpc.Core;
using Grpc.Health.V1;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace InventorySystem.OrderService.HealthChecks;

/// <summary>
/// Kiểm tra Inventory Service qua giao thức health check chuẩn của gRPC (grpc.health.v1.Health/Check), trên cùng cổng
/// gRPC mà Order Service dùng để giữ hàng. Gọi một lần, không retry; quá HealthChecks:TimeoutSeconds thì lời gọi bị huỷ.
/// </summary>
public sealed class InventoryServiceHealthCheck(Health.HealthClient client) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var reply = await client.CheckAsync(new HealthCheckRequest(), cancellationToken: cancellationToken);
            return reply.Status == HealthCheckResponse.Types.ServingStatus.Serving
                ? HealthCheckResult.Healthy("Inventory Service sẵn sàng")
                : new HealthCheckResult(context.Registration.FailureStatus,
                    $"Inventory Service đang chạy nhưng chưa sẵn sàng ({reply.Status})");
        }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.Cancelled or StatusCode.DeadlineExceeded)
        {
            return new HealthCheckResult(context.Registration.FailureStatus,
                $"Inventory Service không phản hồi trong {context.Registration.Timeout.TotalSeconds:0.#} giây");
        }
        catch (RpcException ex)
        {
            return new HealthCheckResult(context.Registration.FailureStatus,
                $"Không gọi được Inventory Service ({ex.StatusCode})");
        }
    }
}
