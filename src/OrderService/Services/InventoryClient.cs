using System.Diagnostics;
using Grpc.Core;
using InventorySystem.Contracts.Inventory;
using Microsoft.Extensions.Options;

namespace InventorySystem.OrderService.Services;

/// <summary>
/// Lớp bọc gRPC client gọi sang Inventory Service.
/// - Mỗi lời gọi có deadline (Services:InventoryTimeoutSeconds): Inventory treo thì trả DeadlineExceeded thay vì chờ mãi.
/// - Retry khi lỗi tạm thời được cấu hình ở kênh gRPC (xem Program.cs). Retry an toàn vì
///   ReserveStock/ReleaseStock idempotent theo order_id.
/// </summary>
public sealed class InventoryClient(
    InventoryGrpc.InventoryGrpcClient grpc,
    IOptions<InventoryClientOptions> options,
    ILogger<InventoryClient> logger)
{
    private DateTime Deadline => DateTime.UtcNow.AddSeconds(options.Value.InventoryTimeoutSeconds);

    public async Task<IReadOnlyList<Product>> GetProductsAsync(CancellationToken ct)
    {
        logger.LogInformation("Gọi gRPC Inventory.GetProducts");
        var reply = await grpc.GetProductsAsync(new GetProductsRequest(), deadline: Deadline, cancellationToken: ct);
        logger.LogInformation("Inventory trả về {Count} sản phẩm", reply.Products.Count);
        return reply.Products;
    }

    /// <summary>
    /// Yêu cầu Inventory giữ hàng cho đơn. order_id là khoá để Inventory nhận biết đơn khi gọi lại.
    /// </summary>
    public async Task<ReserveStockReply> ReserveStockAsync(
        Guid orderId, IEnumerable<(string ProductId, int Quantity)> items, CancellationToken ct)
    {
        var request = new ReserveStockRequest { OrderId = orderId.ToString() };
        request.Items.AddRange(items.Select(i => new OrderLine { ProductId = i.ProductId, Quantity = i.Quantity }));

        logger.LogInformation("Gọi gRPC Inventory.ReserveStock cho đơn {OrderId} ({LineCount} dòng hàng)", orderId, request.Items.Count);
        var started = Stopwatch.GetTimestamp();
        try
        {
            var reply = await grpc.ReserveStockAsync(request, deadline: Deadline, cancellationToken: ct);
            logger.LogInformation("Inventory.ReserveStock đơn {OrderId}: {Result} sau {ElapsedMs:0} ms",
                orderId, reply.Success ? "đã giữ hàng" : "không đủ hàng", Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return reply;
        }
        catch (RpcException ex)
        {
            logger.LogWarning("Inventory.ReserveStock đơn {OrderId} lỗi {StatusCode} sau {ElapsedMs:0} ms",
                orderId, ex.StatusCode, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            throw;
        }
    }

    /// <summary>
    /// Yêu cầu Inventory hoàn trả số lượng đã giữ cho đơn. Gọi nhiều lần vẫn an toàn (idempotent).
    /// </summary>
    public async Task<ReleaseStockReply> ReleaseStockAsync(Guid orderId, CancellationToken ct)
    {
        logger.LogInformation("Gọi gRPC Inventory.ReleaseStock cho đơn {OrderId}", orderId);
        var reply = await grpc.ReleaseStockAsync(new ReleaseStockRequest { OrderId = orderId.ToString() }, deadline: Deadline, cancellationToken: ct);
        logger.LogInformation("Inventory.ReleaseStock đơn {OrderId}: {Message}", orderId, reply.Message);
        return reply;
    }
}
