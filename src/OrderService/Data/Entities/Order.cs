namespace InventorySystem.OrderService.Data.Entities;

/// <summary>
/// Đơn hàng lưu trong Order DB. Chỉ Order Service được truy cập CSDL này.
/// </summary>
public sealed class Order
{
    public Guid Id { get; set; }

    public required string CustomerName { get; set; }

    public OrderStatus Status { get; set; } = OrderStatus.Pending;

    /// <summary>Lý do khi đơn bị từ chối hoặc xử lý thất bại (hiển thị cho người dùng).</summary>
    public string? StatusReason { get; set; }

    /// <summary>Mã giữ hàng do Inventory Service trả về khi ReserveStock thành công.</summary>
    public string? ReservationId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public List<OrderItem> Items { get; set; } = [];
}

public enum OrderStatus
{
    /// <summary>Đã lưu đơn, đang chờ Inventory giữ hàng.</summary>
    Pending,

    /// <summary>Inventory đã giữ đủ hàng cho đơn.</summary>
    Confirmed,

    /// <summary>Không đủ hàng, đơn bị từ chối.</summary>
    Rejected,

    /// <summary>Không xử lý được do lỗi hệ thống (ví dụ Inventory Service không phản hồi).</summary>
    Failed,
}
