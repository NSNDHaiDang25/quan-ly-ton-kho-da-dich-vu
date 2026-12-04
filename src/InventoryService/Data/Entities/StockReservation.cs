namespace InventorySystem.InventoryService.Data.Entities;

/// <summary>
/// Một dòng giữ hàng cho một sản phẩm trong một đơn hàng.
/// Cặp (OrderId, ProductId) là duy nhất để ReserveStock gọi lại với cùng order_id không trừ kho lần hai.
/// </summary>
public sealed class StockReservation
{
    public Guid Id { get; set; }

    public required string OrderId { get; set; }

    public required string ProductId { get; set; }

    public Product? Product { get; set; }

    public int Quantity { get; set; }

    public ReservationStatus Status { get; set; } = ReservationStatus.Reserved;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ReleasedAt { get; set; }
}

public enum ReservationStatus
{
    /// <summary>Đang giữ hàng cho đơn.</summary>
    Reserved,

    /// <summary>Đã hoàn trả số lượng về kho (đơn huỷ hoặc xử lý lỗi).</summary>
    Released,
}
