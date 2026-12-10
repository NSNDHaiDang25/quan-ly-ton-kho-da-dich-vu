using InventorySystem.Client.Api;

namespace InventorySystem.Client.Views;

/// <summary>
/// Hiển thị dữ liệu từ Order API ra console dưới dạng dễ đọc (bảng, nhãn tiếng Việt) thay cho JSON thô.
/// </summary>
public static class ConsoleView
{
    public static void Health(HealthDto health)
    {
        var healthy = health.Status == "Healthy";
        Console.Write("Order Service: ");
        WriteColored(healthy ? "hoạt động bình thường" : "không ổn định", healthy ? ConsoleColor.Green : ConsoleColor.Red);
        Console.WriteLine($" ({health.Status})");
        Console.WriteLine($"Order DB     : {(health.Database == "Connected" ? "đã kết nối" : "không kết nối được")} ({health.Database})");
        Console.WriteLine($"Thời điểm    : {FormatTime(health.Time)}");
    }

    public static void Products(IReadOnlyList<ProductDto> products)
    {
        if (products.Count == 0)
        {
            Console.WriteLine("Inventory chưa có sản phẩm nào.");
            return;
        }

        var table = new ConsoleTable(("Mã", false), ("SKU", false), ("Tên", false), ("Còn", true), ("Đang giữ", true));
        foreach (var p in products.OrderBy(p => p.Id, StringComparer.Ordinal))
        {
            table.AddRow(p.Id, p.Sku, p.Name, p.AvailableQuantity, p.ReservedQuantity);
        }

        table.Write(Console.Out);

        var outOfStock = products.Where(p => p.AvailableQuantity == 0).Select(p => p.Id).ToList();
        Console.Write($"{products.Count} sản phẩm, tổng còn {products.Sum(p => p.AvailableQuantity)}, " +
                      $"đang giữ cho đơn {products.Sum(p => p.ReservedQuantity)}.");
        if (outOfStock.Count > 0)
        {
            Console.Write(" ");
            WriteColored($"Hết hàng: {string.Join(", ", outOfStock)}.", ConsoleColor.Yellow);
        }

        Console.WriteLine();
    }

    /// <summary>Thời điểm theo giờ máy chạy client, dạng dd/MM/yyyy HH:mm:ss.</summary>
    public static string FormatTime(DateTimeOffset time) => time.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss");

    /// <summary>
    /// In chữ có màu (chỉ có tác dụng khi chạy trên terminal; khi chuyển hướng output ra file/pipe thì in chữ thường).
    /// </summary>
    public static void WriteColored(string text, ConsoleColor color)
    {
        Console.ForegroundColor = color;
        Console.Write(text);
        Console.ResetColor();
    }
}
