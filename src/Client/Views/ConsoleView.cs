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

    /// <summary>Dòng kết luận sau khi tạo đơn, theo mã HTTP của POST /orders (201/409/503) và đơn vừa tạo.</summary>
    public static void OrderOutcome(int statusCode, OrderDto order)
    {
        switch (statusCode)
        {
            case 201:
                WriteLineColored("Tạo đơn thành công (HTTP 201): Inventory đã giữ đủ hàng.", ConsoleColor.Green);
                break;
            case 409:
                WriteLineColored("Đơn bị từ chối (HTTP 409): không đủ hàng, xem lý do ở trên. Tồn kho không thay đổi.", ConsoleColor.Red);
                break;
            case 503 when WillRetry(order):
                WriteLineColored("Inventory Service tạm thời không khả dụng (HTTP 503). Đơn đã được lưu ở trạng thái Failed, " +
                                 "hệ thống sẽ tự thử lại; tra cứu lại đơn sau ít phút.", ConsoleColor.Yellow);
                break;
            case 503:
                // Hết lượt thử ngay lần đầu (OrderProcessing__MaxAttempts=1): đơn không được thử giữ hàng lại nữa.
                WriteLineColored("Inventory Service tạm thời không khả dụng (HTTP 503). Đơn đã được lưu ở trạng thái Failed " +
                                 "và không được thử lại nữa; vui lòng đặt lại đơn.", ConsoleColor.Red);
                break;
            default:
                Console.WriteLine($"HTTP {statusCode}");
                break;
        }
    }

    /// <summary>
    /// Thông báo lỗi rõ ràng cho một lời gọi không thành công: mất kết nối/hết thời gian chờ,
    /// 400 (liệt kê từng trường sai), 404, 409, 503 và các lỗi phía máy chủ.
    /// </summary>
    public static void Error<T>(ApiResult<T> result) where T : class
    {
        if (!result.HasResponse)
        {
            WriteLineColored($"Lỗi kết nối: {result.TransportError}", ConsoleColor.Red);
            Console.WriteLine("Kiểm tra Order Service đã chạy (docker compose up) và biến môi trường ORDER_API_URL.");
            return;
        }

        var status = result.StatusCode!.Value;
        var detail = result.Problem?.Detail ?? result.Problem?.Title;
        switch (status)
        {
            case 400:
                WriteLineColored("Dữ liệu không hợp lệ (HTTP 400), đơn hàng chưa được tạo:", ConsoleColor.Red);
                var errors = result.Problem?.Errors;
                if (errors is null || errors.Count == 0)
                {
                    Console.WriteLine($"  - {detail ?? "yêu cầu không đúng định dạng."}");
                    break;
                }

                foreach (var (field, messages) in errors)
                {
                    foreach (var message in messages)
                    {
                        Console.WriteLine($"  - {FieldName(field)}: {message}");
                    }
                }

                break;
            case 404:
                WriteLineColored($"Không tìm thấy (HTTP 404): {detail ?? "đường dẫn hoặc dữ liệu không tồn tại."}", ConsoleColor.Red);
                break;
            case 409:
                WriteLineColored($"Xung đột dữ liệu (HTTP 409): {detail ?? "yêu cầu không thực hiện được với dữ liệu hiện tại."}", ConsoleColor.Red);
                break;
            case 503:
                WriteLineColored($"Dịch vụ tạm thời không khả dụng (HTTP 503): {detail ?? "Inventory Service không phản hồi."}", ConsoleColor.Yellow);
                Console.WriteLine("Hệ thống vẫn nhận đơn; thử lại sau ít phút khi Inventory Service hoạt động trở lại.");
                break;
            case >= 500:
                WriteLineColored($"Lỗi phía máy chủ (HTTP {status}): {detail ?? "Order Service gặp sự cố."}", ConsoleColor.Red);
                break;
            default:
                WriteLineColored($"Lỗi không mong đợi (HTTP {status}): {detail ?? Shorten(result.Body)}", ConsoleColor.Red);
                break;
        }
    }

    /// <summary>Tên trường tiếng Việt cho khoá lỗi của ValidationProblem, ví dụ items[0].quantity -> "Dòng 1 - số lượng".</summary>
    private static string FieldName(string key)
    {
        var match = System.Text.RegularExpressions.Regex.Match(key, @"^items\[(\d+)\]\.(\w+)$");
        if (match.Success && int.TryParse(match.Groups[1].Value, out var index))
        {
            var part = match.Groups[2].Value switch
            {
                "productId" => "mã sản phẩm",
                "quantity" => "số lượng",
                var other => other,
            };
            return $"Dòng {index + 1} - {part}";
        }

        // items[0]: cả dòng hàng bị trống (null).
        var lineMatch = System.Text.RegularExpressions.Regex.Match(key, @"^items\[(\d+)\]$");
        if (lineMatch.Success && int.TryParse(lineMatch.Groups[1].Value, out var lineIndex))
        {
            return $"Dòng {lineIndex + 1}";
        }

        return key switch
        {
            "customerName" => "Tên khách hàng",
            "items" => "Dòng hàng",
            "body" => "Nội dung yêu cầu",
            _ => key,
        };
    }

    private static string Shorten(string text)
    {
        text = text.Trim();
        return text.Length == 0 ? "không có nội dung." : text.Length <= 200 ? text : text[..200] + "...";
    }

    /// <summary>Giải thích trạng thái đơn bằng tiếng Việt.</summary>
    public static string StatusLabel(OrderDto order) => order.Status switch
    {
        "Pending" => "Đang xử lý",
        "Confirmed" => "Đã xác nhận, hàng đã được giữ",
        "Rejected" => "Bị từ chối",
        "Failed" when IsAwaitingRelease(order) => "Thất bại, đang chờ hoàn trả hàng đã giữ",
        "Failed" when order.NextRetryAt is not null => "Chưa xử lý được, hệ thống sẽ tự thử lại",
        "Failed" => "Thất bại, đã dừng thử lại",
        _ => order.Status,
    };

    // OrderProcessor.GiveUpAsync (Order Service) thêm câu này vào lý do khi đơn đã hết lượt thử nhưng chưa hoàn trả
    // được hàng: đơn vẫn có nextRetryAt nhưng worker chỉ thử hoàn trả hàng, đơn không thể thành Confirmed nữa.
    private const string AwaitingReleaseMarker = "Đang chờ hoàn trả hàng đã giữ";

    private static bool IsAwaitingRelease(OrderDto order)
        => order.Reason?.Contains(AwaitingReleaseMarker, StringComparison.Ordinal) == true;

    /// <summary>Đơn Failed còn được hệ thống tự thử giữ hàng lại (có lịch thử lại và chưa hết lượt thử).</summary>
    private static bool WillRetry(OrderDto order) => order.NextRetryAt is not null && !IsAwaitingRelease(order);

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

    public static void WriteLineColored(string text, ConsoleColor color)
    {
        WriteColored(text, color);
        Console.WriteLine();
    }
}
