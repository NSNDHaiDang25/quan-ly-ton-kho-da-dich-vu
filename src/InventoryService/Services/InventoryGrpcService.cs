using System.Data;
using Grpc.Core;
using InventorySystem.Contracts.Inventory;
using InventorySystem.InventoryService.Data;
using InventorySystem.InventoryService.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Product = InventorySystem.Contracts.Inventory.Product;
using ProductEntity = InventorySystem.InventoryService.Data.Entities.Product;

namespace InventorySystem.InventoryService.Services;

/// <summary>
/// Cài đặt gRPC server cho Inventory Service.
/// Tuần 2: GetProducts và CheckStock đọc từ Inventory DB.
/// Tuần 3: ReserveStock giữ hàng cho đơn trong một transaction.
/// Tuần 4: an toàn khi nhiều đơn đồng thời (transaction + optimistic concurrency, thử lại khi xung đột),
/// ReserveStock idempotent theo order_id, ReleaseStock hoàn trả hàng.
/// </summary>
public sealed class InventoryGrpcService(InventoryDbContext db, ILogger<InventoryGrpcService> logger)
    : InventoryGrpc.InventoryGrpcBase
{
    /// <summary>Số lần thử lại tối đa khi gặp xung đột cập nhật đồng thời.</summary>
    private const int MaxConcurrencyAttempts = 10;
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
    /// - Tất cả dòng hàng được giữ trong cùng một transaction: thiếu bất kỳ sản phẩm nào thì không giữ gì cả.
    /// - Nhiều đơn đồng thời: cột xmin của Products là concurrency token; giao dịch lưu sau gặp xung đột
    ///   sẽ đọc lại số liệu mới và thử lại, nên tồn kho không bao giờ bị trừ quá số lượng có.
    /// - Idempotent: gọi lại với cùng order_id (ví dụ client retry) trả về kết quả cũ, không trừ kho lần hai.
    /// </summary>
    public override async Task<ReserveStockReply> ReserveStock(ReserveStockRequest request, ServerCallContext context)
    {
        var orderId = StockRequestValidator.RequireOrderId(request.OrderId);
        using var logScope = logger.BeginScope("OrderId:{OrderId}", orderId);
        var requested = StockRequestValidator.MergeLines(request.Items);
        var ct = context.CancellationToken;

        for (var attempt = 1; attempt <= MaxConcurrencyAttempts; attempt++)
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

            // Đọc Products trước, StockReservations sau: ở mức READ COMMITTED mỗi câu SELECT thấy dữ liệu mới nhất
            // lúc nó chạy. Nếu đọc ngược lại, yêu cầu trùng order_id vừa giữ hết hàng và COMMIT giữa hai câu đọc
            // sẽ làm lời gọi này báo "không đủ hàng" cho một đơn thật ra đã giữ được hàng.
            var ids = requested.Keys.ToList();
            var products = await db.Products
                .Where(p => ids.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, ct);

            var existing = await db.StockReservations
                .AsNoTracking()
                .Where(r => r.OrderId == orderId)
                .ToListAsync(ct);

            if (existing.Count > 0)
            {
                return AlreadyReserved(orderId, existing);
            }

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

            try
            {
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Một đơn khác vừa cập nhật cùng sản phẩm: đọc lại số liệu và thử lại.
                logger.LogInformation("gRPC ReserveStock đơn {OrderId}: xung đột cập nhật tồn kho, thử lại lần {Attempt}", orderId, attempt);
                await DelayBeforeRetryAsync(attempt, ct);
                continue;
            }
            catch (DbUpdateException ex) when (IsUniqueViolation(ex))
            {
                // Cùng order_id đang được giữ hàng bởi một yêu cầu song song: vòng lặp sau sẽ trả về kết quả đã giữ.
                logger.LogInformation("gRPC ReserveStock đơn {OrderId}: yêu cầu trùng đang xử lý song song, đọc lại kết quả", orderId);
                continue;
            }

            logger.LogInformation("gRPC ReserveStock đơn {OrderId}: đã giữ {LineCount} dòng hàng (lần thử {Attempt})",
                orderId, requested.Count, attempt);

            return new ReserveStockReply
            {
                Success = true,
                ReservationId = orderId,
                Message = "Đã giữ hàng cho đơn.",
            };
        }

        logger.LogWarning("gRPC ReserveStock đơn {OrderId}: vẫn xung đột sau {MaxAttempts} lần thử", orderId, MaxConcurrencyAttempts);
        throw new RpcException(new Status(StatusCode.Aborted, "Tồn kho đang được cập nhật đồng thời, vui lòng thử lại."));
    }

    /// <summary>
    /// Hoàn trả số lượng đã giữ cho đơn (đơn huỷ hoặc Order Service xử lý lỗi sau khi đã giữ hàng).
    /// Idempotent: đơn không còn dòng giữ hàng nào ở trạng thái Reserved thì trả về thành công, không thay đổi dữ liệu.
    /// </summary>
    public override async Task<ReleaseStockReply> ReleaseStock(ReleaseStockRequest request, ServerCallContext context)
    {
        var orderId = StockRequestValidator.RequireOrderId(request.OrderId);
        using var logScope = logger.BeginScope("OrderId:{OrderId}", orderId);
        var ct = context.CancellationToken;

        for (var attempt = 1; attempt <= MaxConcurrencyAttempts; attempt++)
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

            // FOR UPDATE: hai lời gọi ReleaseStock trùng order_id phải chờ nhau. Lời gọi sau, khi nhận được khoá,
            // PostgreSQL kiểm tra lại điều kiện Status nên không còn thấy dòng vừa Released và không cộng kho lần hai
            // (xmin của Products không đủ: lời gọi sau có thể đọc Products sau khi lời gọi trước đã COMMIT).
            var reservations = await db.StockReservations
                .FromSql($"""
                    SELECT * FROM "StockReservations"
                    WHERE "OrderId" = {orderId} AND "Status" = {nameof(ReservationStatus.Reserved)}
                    ORDER BY "ProductId"
                    FOR UPDATE
                    """)
                .ToListAsync(ct);

            if (reservations.Count == 0)
            {
                logger.LogInformation("gRPC ReleaseStock đơn {OrderId}: không có hàng đang giữ", orderId);
                return new ReleaseStockReply { Success = true, Message = "Không có hàng đang giữ cho đơn." };
            }

            var ids = reservations.Select(r => r.ProductId).ToList();
            var products = await db.Products
                .Where(p => ids.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, ct);

            var now = DateTimeOffset.UtcNow;
            foreach (var reservation in reservations)
            {
                var product = products[reservation.ProductId];
                product.AvailableQuantity += reservation.Quantity;
                product.ReservedQuantity -= reservation.Quantity;
                product.UpdatedAt = now;

                reservation.Status = ReservationStatus.Released;
                reservation.ReleasedAt = now;
            }

            try
            {
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                logger.LogInformation("gRPC ReleaseStock đơn {OrderId}: xung đột cập nhật tồn kho, thử lại lần {Attempt}", orderId, attempt);
                await DelayBeforeRetryAsync(attempt, ct);
                continue;
            }

            logger.LogInformation("gRPC ReleaseStock đơn {OrderId}: đã hoàn trả {LineCount} dòng hàng", orderId, reservations.Count);
            return new ReleaseStockReply { Success = true, Message = $"Đã hoàn trả {reservations.Count} dòng hàng về kho." };
        }

        logger.LogWarning("gRPC ReleaseStock đơn {OrderId}: vẫn xung đột sau {MaxAttempts} lần thử", orderId, MaxConcurrencyAttempts);
        throw new RpcException(new Status(StatusCode.Aborted, "Tồn kho đang được cập nhật đồng thời, vui lòng thử lại."));
    }

    private ReserveStockReply AlreadyReserved(string orderId, List<StockReservation> existing)
    {
        if (existing.All(r => r.Status == ReservationStatus.Released))
        {
            // Đơn đã được hoàn trả hàng trước đó: không giữ lại lần nữa với cùng order_id.
            logger.LogWarning("gRPC ReserveStock đơn {OrderId}: hàng của đơn đã được hoàn trả trước đó", orderId);
            throw new RpcException(new Status(StatusCode.FailedPrecondition,
                $"Hàng của đơn {orderId} đã được hoàn trả, không thể giữ lại với cùng order_id."));
        }

        logger.LogInformation("gRPC ReserveStock đơn {OrderId}: đã giữ hàng trước đó, trả về kết quả cũ (idempotent)", orderId);
        return new ReserveStockReply
        {
            Success = true,
            ReservationId = orderId,
            Message = "Đơn đã được giữ hàng trước đó.",
        };
    }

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

    private static bool IsUniqueViolation(DbUpdateException ex)
        => ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    /// <summary>Chờ ngắn, ngẫu nhiên trước khi thử lại để các giao dịch xung đột không va nhau tiếp.</summary>
    private static Task DelayBeforeRetryAsync(int attempt, CancellationToken ct)
        => Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(10, 30) * attempt), ct);
}
