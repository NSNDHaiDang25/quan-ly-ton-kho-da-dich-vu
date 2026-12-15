using Grpc.Core;
using Grpc.Health.V1;

namespace InventorySystem.OrderService.Tests.Fakes;

/// <summary>
/// Client giả của giao thức health check gRPC (grpc.health.v1.Health) bên Inventory. Mặc định trả SERVING.
/// </summary>
public sealed class FakeHealthClient : Health.HealthClient
{
    public Func<HealthCheckResponse> OnCheck { get; set; } =
        () => new HealthCheckResponse { Status = HealthCheckResponse.Types.ServingStatus.Serving };

    private int _checkCount;

    /// <summary>Số lần Order Service đã gọi Health/Check.</summary>
    public int CheckCount => Volatile.Read(ref _checkCount);

    public override AsyncUnaryCall<HealthCheckResponse> CheckAsync(HealthCheckRequest request, CallOptions options)
    {
        Interlocked.Increment(ref _checkCount);
        return FakeInventoryGrpcClient.Call(OnCheck);
    }
}
