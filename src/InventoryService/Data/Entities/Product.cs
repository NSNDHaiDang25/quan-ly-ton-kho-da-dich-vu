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

    public List<StockReservation> Reservations { get; set; } = [];
}
