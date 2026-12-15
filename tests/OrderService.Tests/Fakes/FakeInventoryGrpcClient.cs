using System.Collections.Concurrent;
using Grpc.Core;
using InventorySystem.Contracts.Inventory;

namespace InventorySystem.OrderService.Tests.Fakes;

/// <summary>
/// gRPC client giả thay cho Inventory Service thật: ghi đè các phương thức ảo của client sinh từ inventory.proto,
/// trả kết quả hoặc ném RpcException theo hàm cấu hình trong từng test, đồng thời ghi lại các request đã nhận.
/// InventoryClient (lớp bọc thật) vẫn được dùng nguyên vẹn phía trên client giả này.
/// </summary>
public sealed class FakeInventoryGrpcClient : InventoryGrpc.InventoryGrpcClient
{
    public const string DefaultReservationId = "RES-TEST";

    /// <summary>Xử lý ReserveStock; mặc định giữ hàng thành công.</summary>
    public Func<ReserveStockRequest, ReserveStockReply> OnReserve { get; set; } =
        _ => new ReserveStockReply { Success = true, ReservationId = DefaultReservationId, Message = "Đã giữ hàng" };

    /// <summary>Xử lý ReleaseStock; mặc định hoàn trả thành công.</summary>
    public Func<ReleaseStockRequest, ReleaseStockReply> OnRelease { get; set; } =
        _ => new ReleaseStockReply { Success = true, Message = "Đã hoàn trả" };

    /// <summary>Xử lý GetProducts; mặc định danh sách rỗng.</summary>
    public Func<GetProductsReply> OnGetProducts { get; set; } = () => new GetProductsReply();

    public ConcurrentQueue<ReserveStockRequest> ReserveCalls { get; } = new();

    public ConcurrentQueue<ReleaseStockRequest> ReleaseCalls { get; } = new();

    /// <summary>Tạo RpcException như khi Inventory (hoặc kênh gRPC) trả mã lỗi.</summary>
    public static RpcException Error(StatusCode code, string detail = "lỗi giả lập")
        => new(new Status(code, detail));

    public override AsyncUnaryCall<ReserveStockReply> ReserveStockAsync(ReserveStockRequest request, CallOptions options)
    {
        ReserveCalls.Enqueue(request);
        return Call(() => OnReserve(request));
    }

    public override AsyncUnaryCall<ReleaseStockReply> ReleaseStockAsync(ReleaseStockRequest request, CallOptions options)
    {
        ReleaseCalls.Enqueue(request);
        return Call(() => OnRelease(request));
    }

    public override AsyncUnaryCall<GetProductsReply> GetProductsAsync(GetProductsRequest request, CallOptions options)
        => Call(OnGetProducts);

    /// <summary>
    /// Đóng gói kết quả thành AsyncUnaryCall: RpcException do hàm xử lý ném ra được trả qua Task lỗi,
    /// giống lời gọi gRPC thật (lỗi xuất hiện khi await, không phải lúc gọi phương thức).
    /// </summary>
    internal static AsyncUnaryCall<T> Call<T>(Func<T> handler)
    {
        Task<T> response;
        Status status;
        try
        {
            response = Task.FromResult(handler());
            status = Status.DefaultSuccess;
        }
        catch (RpcException ex)
        {
            response = Task.FromException<T>(ex);
            status = ex.Status;
        }

        return new AsyncUnaryCall<T>(response, Task.FromResult(new Metadata()), () => status, () => new Metadata(), () => { });
    }
}
