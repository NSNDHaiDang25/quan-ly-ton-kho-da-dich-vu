using Grpc.Core;
using InventorySystem.Contracts.Inventory;
using InventorySystem.InventoryService.Data;
using InventorySystem.InventoryService.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Product = InventorySystem.Contracts.Inventory.Product;
using ProductEntity = InventorySystem.InventoryService.Data.Entities.Product;

namespace InventorySystem.InventoryService.Services;

/// <summary>
/// Cài đặt gRPC server cho Inventory Service.
/// Tuần 2: GetProducts và CheckStock đọc từ Inventory DB.
/// Tuần 3: ReserveStock giữ hàng cho đơn trong một transaction.
/// ReleaseStock và xử lý nhiều đơn đồng thời cài đặt ở tuần 4.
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

    /// <summary>
    /// Giữ hàng cho một đơn: trừ AvailableQuantity, cộng ReservedQuantity và ghi StockReservations.
    /// Tất cả dòng hàng được giữ trong cùng một transaction: thiếu bất kỳ sản phẩm nào thì không giữ gì cả.
    /// </summary>
    public override async Task<ReserveStockReply> ReserveStock(ReserveStockRequest request, ServerCallContext context)
    {
        var orderId = StockRequestValidator.RequireOrderId(request.OrderId);
        var requested = StockRequestValidator.MergeLines(request.Items);
        var ct = context.CancellationToken;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        var ids = requested.Keys.ToList();
        var products = await db.Products
            .Where(p => ids.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, ct);

        var shortages = FindShortages(requested, products);
        if (shortages.Count > 0)
        {
            logger.LogInformation("gRPC ReserveStock đơn {OrderId}: không đủ hàng ({Count} sản phẩm)", orderId, shortages.Count);
            var rejected = new ReserveStockReply { Success = false, Message = "Không đủ hàng cho đơn." };
            rejected.Shortages.AddRange(shortages);
            return rejected;
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var (productId, quantity) in requested)
        {
            var product = products[productId];
            product.AvailableQuantity -= quantity;
            product.ReservedQuantity += quantity;
            product.UpdatedAt = now;

            db.StockReservations.Add(new StockReservation
            {
                Id = Guid.CreateVersion7(),
                OrderId = orderId,
                ProductId = productId,
                Quantity = quantity,
                Status = ReservationStatus.Reserved,
                CreatedAt = now,
            });
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        logger.LogInformation("gRPC ReserveStock đơn {OrderId}: đã giữ {LineCount} dòng hàng", orderId, requested.Count);

        return new ReserveStockReply
        {
            Success = true,
            ReservationId = orderId,
            Message = "Đã giữ hàng cho đơn.",
        };
    }

    public override Task<ReleaseStockReply> ReleaseStock(ReleaseStockRequest request, ServerCallContext context)
        => throw NotYet(nameof(ReleaseStock));

    private static List<StockShortage> FindShortages(
        Dictionary<string, int> requested, Dictionary<string, ProductEntity> products)
    {
        var shortages = new List<StockShortage>();
        foreach (var (productId, quantity) in requested)
        {
            var inStock = products.TryGetValue(productId, out var product) ? product.AvailableQuantity : 0;
            if (inStock < quantity)
            {
                shortages.Add(new StockShortage { ProductId = productId, Requested = quantity, Available = inStock });
            }
        }

        return shortages;
    }

    private RpcException NotYet(string method)
    {
        logger.LogWarning("gRPC {Method} chưa được cài đặt", method);
        return new RpcException(new Status(StatusCode.Unimplemented, $"{method} sẽ được cài đặt ở các tuần tiếp theo."));
    }
}
