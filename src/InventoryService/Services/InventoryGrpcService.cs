using Grpc.Core;
using InventorySystem.Contracts.Inventory;
using InventorySystem.InventoryService.Data;
using Microsoft.EntityFrameworkCore;

namespace InventorySystem.InventoryService.Services;

/// <summary>
/// Cài đặt gRPC server cho Inventory Service.
/// Tuần 2: GetProducts và CheckStock đọc từ Inventory DB.
/// ReserveStock/ReleaseStock sẽ cài đặt ở tuần 3-4.
/// </summary>
public sealed class InventoryGrpcService(InventoryDbContext db, ILogger<InventoryGrpcService> logger)
    : InventoryGrpc.InventoryGrpcBase
{
    public override async Task<GetProductsReply> GetProducts(GetProductsRequest request, ServerCallContext context)
    {
        logger.LogInformation("gRPC GetProducts từ {Peer}", context.Peer);

        var products = await db.Products
            .AsNoTracking()
            .OrderBy(p => p.Id)
            .Select(p => new Product
            {
                Id = p.Id,
                Sku = p.Sku,
                Name = p.Name,
                AvailableQuantity = p.AvailableQuantity,
                ReservedQuantity = p.ReservedQuantity,
            })
            .ToListAsync(context.CancellationToken);

        var reply = new GetProductsReply();
        reply.Products.AddRange(products);
        return reply;
    }

    /// <summary>
    /// Kiểm tra tồn kho cho các dòng hàng, không thay đổi dữ liệu.
    /// Sản phẩm không tồn tại được coi là thiếu hàng với available = 0.
    /// </summary>
    public override async Task<CheckStockReply> CheckStock(CheckStockRequest request, ServerCallContext context)
    {
        var requested = StockRequestValidator.MergeLines(request.Items);

        var ids = requested.Keys.ToList();
        var available = await db.Products
            .AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.AvailableQuantity, context.CancellationToken);

        var reply = new CheckStockReply();
        foreach (var (productId, quantity) in requested)
        {
            var inStock = available.GetValueOrDefault(productId, 0);
            if (inStock < quantity)
            {
                reply.Shortages.Add(new StockShortage
                {
                    ProductId = productId,
                    Requested = quantity,
                    Available = inStock,
                });
            }
        }

        reply.IsAvailable = reply.Shortages.Count == 0;

        logger.LogInformation("gRPC CheckStock {LineCount} dòng hàng: {Result}",
            requested.Count, reply.IsAvailable ? "đủ hàng" : $"thiếu {reply.Shortages.Count} sản phẩm");

        return reply;
    }

    public override Task<ReserveStockReply> ReserveStock(ReserveStockRequest request, ServerCallContext context)
        => throw NotYet(nameof(ReserveStock));

    public override Task<ReleaseStockReply> ReleaseStock(ReleaseStockRequest request, ServerCallContext context)
        => throw NotYet(nameof(ReleaseStock));

    private RpcException NotYet(string method)
    {
        logger.LogWarning("gRPC {Method} chưa được cài đặt", method);
        return new RpcException(new Status(StatusCode.Unimplemented, $"{method} sẽ được cài đặt ở các tuần tiếp theo."));
    }
}
