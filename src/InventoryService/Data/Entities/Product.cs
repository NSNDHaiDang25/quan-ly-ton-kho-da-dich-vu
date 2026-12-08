namespace InventorySystem.InventoryService.Data.Entities;

/// <summary>
/// Sản phẩm trong kho.
/// AvailableQuantity: số lượng còn có thể bán; ReservedQuantity: số lượng đã giữ cho các đơn hàng.
/// </summary>
public sealed class Product
{
    public required string Id { get; set; }

    public required string Sku { get; set; }

    public required string Name { get; set; }

    public int AvailableQuantity { get; set; }

    public int ReservedQuantity { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>
    /// Concurrency token (cột hệ thống xmin của PostgreSQL). Hai giao dịch cùng sửa một sản phẩm
    /// thì giao dịch lưu sau sẽ nhận DbUpdateConcurrencyException thay vì ghi đè số liệu của nhau.
    /// </summary>
    public uint Version { get; set; }

    public List<StockReservation> Reservations { get; set; } = [];
}
