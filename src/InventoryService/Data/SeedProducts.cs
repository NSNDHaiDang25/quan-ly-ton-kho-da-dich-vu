namespace InventorySystem.InventoryService.Data;

/// <summary>
/// Dữ liệu sản phẩm mẫu, được ghi vào Inventory DB lần đầu khởi động (khi bảng Products còn trống).
/// </summary>
public static class SeedProducts
{
    public sealed record ProductItem(string Id, string Sku, string Name, int AvailableQuantity, int ReservedQuantity);

    public static readonly IReadOnlyList<ProductItem> Items =
    [
        new("P001", "SKU-KB-01", "Bàn phím cơ", 50, 0),
        new("P002", "SKU-MS-01", "Chuột không dây", 120, 0),
        new("P003", "SKU-MN-24", "Màn hình 24 inch", 15, 0),
        new("P004", "SKU-HP-01", "Tai nghe", 0, 0),
        new("P005", "SKU-SSD-512", "Ổ cứng SSD 512GB", 30, 0),
        new("P006", "SKU-WC-01", "Webcam Full HD", 8, 0),
    ];
}
