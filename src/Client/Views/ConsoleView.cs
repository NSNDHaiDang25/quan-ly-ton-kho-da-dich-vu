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

    /// <summary>
    /// Thông tin đơn hàng: trạng thái (kèm giải thích), lý do, số lần thử, lịch thử lại và bảng các dòng hàng.
    /// </summary>
    public static void Order(OrderDto order)
    {
        Field("Mã đơn", order.Id.ToString());
        Field("Khách hàng", order.CustomerName);
        Console.Write(Label("Trạng thái"));
        WriteColored(StatusLabel(order), StatusColor(order.Status));
        Console.WriteLine($" ({order.Status})");
        if (!string.IsNullOrWhiteSpace(order.Reason)) Field("Lý do", order.Reason);
        if (!string.IsNullOrWhiteSpace(order.ReservationId)) Field("Mã giữ hàng", order.ReservationId);
        Field("Số lần xử lý", order.ProcessingAttempts.ToString());
        if (order.NextRetryAt is { } nextRetryAt) Field("Thử lại lúc", FormatTime(nextRetryAt));
        Field("Tạo lúc", FormatTime(order.CreatedAt));
        Field("Cập nhật lúc", FormatTime(order.UpdatedAt));

        var table = new ConsoleTable(("STT", true), ("Mã sản phẩm", false), ("Số lượng", true));
        for (var i = 0; i < order.Items.Count; i++)
        {
            table.AddRow(i + 1, order.Items[i].ProductId, order.Items[i].Quantity);
        }

        Console.WriteLine("Dòng hàng:");
        table.Write(Console.Out);
        Console.WriteLine($"Tổng: {order.Items.Count} dòng hàng, {order.Items.Sum(i => i.Quantity)} sản phẩm.");
    }

    /// <summary>Giải thích trạng thái đơn bằng tiếng Việt.</summary>
    public static string StatusLabel(OrderDto order) => order.Status switch
    {
        "Pending" => "Đang xử lý",
        "Confirmed" => "Đã xác nhận, hàng đã được giữ",
        "Rejected" => "Bị từ chối",
        "Failed" when order.NextRetryAt is not null => "Chưa xử lý được, hệ thống sẽ tự thử lại",
        "Failed" => "Thất bại, đã dừng thử lại",
        _ => order.Status,
    };

    private static ConsoleColor StatusColor(string status) => status switch
    {
        "Confirmed" => ConsoleColor.Green,
        "Rejected" => ConsoleColor.Red,
        "Failed" => ConsoleColor.Yellow,
        _ => ConsoleColor.Cyan,
    };

    private const int LabelWidth = 13;

    private static string Label(string label) => label.PadRight(LabelWidth) + ": ";

    private static void Field(string label, string value) => Console.WriteLine(Label(label) + value);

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
