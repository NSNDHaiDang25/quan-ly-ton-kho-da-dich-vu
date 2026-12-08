using Grpc.Core;
using InventorySystem.Contracts.Inventory;
using InventorySystem.OrderService.Data;
using InventorySystem.OrderService.Data.Entities;

namespace InventorySystem.OrderService.Services;

/// <summary>
/// Luồng xử lý một đơn hàng:
/// 1. Lưu đơn vào Order DB với trạng thái Pending.
/// 2. Gọi Inventory.ReserveStock qua gRPC.
/// 3. Cập nhật trạng thái: Confirmed (giữ được hàng), Rejected (thiếu hàng), Failed (lỗi khi gọi Inventory).
/// </summary>
public sealed class OrderProcessor(
    OrderDbContext db,
    InventoryClient inventory,
    TimeProvider time,
    ILogger<OrderProcessor> logger)
{
    public sealed record NewOrderLine(string ProductId, int Quantity);

    public async Task<Order> CreateAsync(string customerName, IEnumerable<NewOrderLine> lines, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var order = new Order
        {
            Id = Guid.CreateVersion7(),
            CustomerName = customerName.Trim(),
            Status = OrderStatus.Pending,
            CreatedAt = now,
            UpdatedAt = now,
            // Gộp các dòng trùng sản phẩm để mỗi sản phẩm chỉ có một dòng trong đơn.
            Items = lines
                .GroupBy(l => l.ProductId.Trim(), StringComparer.Ordinal)
                .Select(g => new OrderItem
                {
                    Id = Guid.CreateVersion7(),
                    ProductId = g.Key,
                    Quantity = g.Sum(l => l.Quantity),
                })
                .ToList(),
        };

        db.Orders.Add(order);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Đã lưu đơn {OrderId} (Pending), {LineCount} dòng hàng", order.Id, order.Items.Count);

        await ReserveAsync(order);
        return order;
    }

    /// <summary>
    /// Gọi ReserveStock và lưu kết quả. Không dùng CancellationToken của request HTTP
    /// để đơn vẫn được cập nhật trạng thái kể cả khi client ngắt kết nối giữa chừng.
    /// </summary>
    private async Task ReserveAsync(Order order)
    {
        try
        {
            var reply = await inventory.ReserveStockAsync(
                order.Id, order.Items.Select(i => (i.ProductId, i.Quantity)), CancellationToken.None);

            if (reply.Success)
            {
                SetStatus(order, OrderStatus.Confirmed, reason: null);
                order.ReservationId = reply.ReservationId;
            }
            else
            {
                SetStatus(order, OrderStatus.Rejected, DescribeShortages(reply));
            }
        }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded)
        {
            logger.LogError(ex, "Không gọi được Inventory Service khi xử lý đơn {OrderId}", order.Id);
            SetStatus(order, OrderStatus.Failed, "Inventory Service tạm thời không khả dụng.");
        }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.InvalidArgument)
        {
            SetStatus(order, OrderStatus.Rejected, ex.Status.Detail);
        }

        await db.SaveChangesAsync(CancellationToken.None);
        logger.LogInformation("Đơn {OrderId} chuyển sang {Status}", order.Id, order.Status);
    }

    private void SetStatus(Order order, OrderStatus status, string? reason)
    {
        order.Status = status;
        order.StatusReason = reason;
        order.UpdatedAt = time.GetUtcNow();
    }

    private static string DescribeShortages(ReserveStockReply reply)
    {
        if (reply.Shortages.Count == 0)
        {
            return string.IsNullOrWhiteSpace(reply.Message) ? "Không đủ hàng." : reply.Message;
        }

        var details = reply.Shortages.Select(s => $"{s.ProductId} (đặt {s.Requested}, còn {s.Available})");
        return "Không đủ hàng: " + string.Join(", ", details);
    }
}
