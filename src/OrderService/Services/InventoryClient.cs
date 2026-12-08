using InventorySystem.Contracts.Inventory;

namespace InventorySystem.OrderService.Services;

/// <summary>
/// Lớp bọc gRPC client gọi sang Inventory Service.
/// Tách riêng để các tuần sau bổ sung retry/timeout/xử lý lỗi tại một chỗ.
/// </summary>
public sealed class InventoryClient(InventoryGrpc.InventoryGrpcClient grpc, ILogger<InventoryClient> logger)
{
    public async Task<IReadOnlyList<Product>> GetProductsAsync(CancellationToken ct)
    {
        logger.LogInformation("Gọi gRPC Inventory.GetProducts");
        var reply = await grpc.GetProductsAsync(new GetProductsRequest(), cancellationToken: ct);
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
        var reply = await grpc.ReserveStockAsync(request, cancellationToken: ct);
        logger.LogInformation("Inventory.ReserveStock đơn {OrderId}: {Result}", orderId, reply.Success ? "đã giữ hàng" : "không đủ hàng");
        return reply;
    }

    /// <summary>
    /// Yêu cầu Inventory hoàn trả số lượng đã giữ cho đơn. Gọi nhiều lần vẫn an toàn (idempotent).
    /// </summary>
    public async Task<ReleaseStockReply> ReleaseStockAsync(Guid orderId, CancellationToken ct)
    {
        logger.LogInformation("Gọi gRPC Inventory.ReleaseStock cho đơn {OrderId}", orderId);
        var reply = await grpc.ReleaseStockAsync(new ReleaseStockRequest { OrderId = orderId.ToString() }, cancellationToken: ct);
        logger.LogInformation("Inventory.ReleaseStock đơn {OrderId}: {Message}", orderId, reply.Message);
        return reply;
    }
}
