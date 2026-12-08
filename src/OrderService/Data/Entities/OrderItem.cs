namespace InventorySystem.OrderService.Data.Entities;

/// <summary>
/// Một dòng hàng của đơn: sản phẩm (mã bên Inventory Service) và số lượng đặt.
/// </summary>
public sealed class OrderItem
{
    public Guid Id { get; set; }

    public Guid OrderId { get; set; }

    public Order? Order { get; set; }

    public required string ProductId { get; set; }

    public int Quantity { get; set; }
}
