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

    /// <summary>Số lần đã gọi ReserveStock cho đơn (tính cả các lần tự thử lại).</summary>
    public int ProcessingAttempts { get; set; }

    /// <summary>
    /// Thời điểm worker sẽ xử lý lại đơn Failed. Null khi đơn đã có kết quả cuối, không cần thử lại.
    /// </summary>
    public DateTimeOffset? NextRetryAt { get; set; }

    /// <summary>Concurrency token (xmin): tránh request và worker cùng ghi đè một đơn.</summary>
    public uint Version { get; set; }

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

    /// <summary>
    /// Không xử lý được do lỗi hệ thống (ví dụ Inventory Service không phản hồi).
    /// Nếu NextRetryAt khác null, worker sẽ tự thử lại; hết số lần thử thì hoàn trả hàng và dừng.
    /// </summary>
    Failed,
}
