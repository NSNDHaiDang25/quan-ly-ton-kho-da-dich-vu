using System.Globalization;
using System.Text;
using InventorySystem.Client.Api;
using InventorySystem.Client.Views;

// Console client gọi Order API qua REST.
// Cấu hình qua biến môi trường:
//   ORDER_API_URL              địa chỉ Order API (mặc định http://localhost:5020)
//   ORDER_API_TIMEOUT_SECONDS  thời gian chờ tối đa cho mỗi lời gọi (mặc định 15 giây)
Console.OutputEncoding = Encoding.UTF8;

var baseUrl = Environment.GetEnvironmentVariable("ORDER_API_URL") ?? "http://localhost:5020";
if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri))
{
    Console.Error.WriteLine($"ORDER_API_URL không hợp lệ: {baseUrl}");
    return 2;
}

var timeoutSeconds = int.TryParse(Environment.GetEnvironmentVariable("ORDER_API_TIMEOUT_SECONDS"),
    NumberStyles.Integer, CultureInfo.InvariantCulture, out var t) && t > 0 ? t : 15;

using var api = new OrderApiClient(baseUri, TimeSpan.FromSeconds(timeoutSeconds));
Guid? lastOrderId = null;

Console.WriteLine("=== Client - Hệ thống quản lý tồn kho đa dịch vụ ===");
Console.WriteLine($"Order API: {baseUri}");

while (true)
{
    Console.WriteLine();
    Console.WriteLine("1. Kiểm tra Order API (GET /health)");
    Console.WriteLine("2. Xem danh sách sản phẩm (GET /products)");
    Console.WriteLine("3. Tạo đơn hàng (POST /orders)");
    Console.WriteLine("4. Tra cứu đơn hàng (GET /orders/{id})");
    Console.WriteLine("0. Thoát");
    Console.Write("Chọn: ");

    var choice = Console.ReadLine()?.Trim();
    if (choice is null or "0") break;

    switch (choice)
    {
        case "1":
            await ShowHealthAsync();
            break;
        case "2":
            await ShowProductsAsync();
            break;
        case "3":
            await CreateOrderAsync();
            break;
        case "4":
            await GetOrderAsync();
            break;
        default:
            Console.WriteLine("Lựa chọn không hợp lệ.");
            break;
    }
}

return 0;

async Task ShowHealthAsync()
{
    var result = await api.GetHealthAsync();
    // /health trả 503 kèm nội dung khi Order DB không kết nối được, nên hiển thị cả trường hợp đó.
    if (result.Value is { } health)
    {
        ConsoleView.Health(health);
        return;
    }

    ConsoleView.Error(result);
}

async Task ShowProductsAsync()
{
    var result = await api.GetProductsAsync();
    if (result.IsSuccess)
    {
        ConsoleView.Products(result.Value!);
        return;
    }

    ConsoleView.Error(result);
}

async Task CreateOrderAsync()
{
    Console.Write("Tên khách hàng: ");
    var customerName = Console.ReadLine()?.Trim() ?? "";

    Console.WriteLine("Nhập từng dòng hàng dạng '<mã sản phẩm> <số lượng>' (ví dụ: P001 2). Dòng trống để kết thúc.");
    var items = new List<CreateOrderLine>();
    while (true)
    {
        Console.Write($"  Dòng {items.Count + 1}: ");
        var line = Console.ReadLine()?.Trim();
        if (string.IsNullOrEmpty(line)) break;

        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !int.TryParse(parts[1], out var quantity))
        {
            Console.WriteLine("  Sai định dạng, cần '<mã sản phẩm> <số lượng>' (ví dụ: P001 2). Nhập lại.");
            continue;
        }

        // Mã sản phẩm trong Inventory viết hoa (P001...), cho phép người dùng gõ chữ thường.
        items.Add(new CreateOrderLine(parts[0].ToUpperInvariant(), quantity));
    }

    if (items.Count == 0)
    {
        Console.WriteLine("Đơn hàng không có dòng hàng nào, huỷ thao tác.");
        return;
    }

    var result = await api.CreateOrderAsync(new CreateOrderRequest(customerName, items));
    // Đơn được lưu cả khi bị từ chối (409) hoặc Inventory không khả dụng (503): vẫn hiển thị đơn để xem lý do.
    if (result.Value is { } order)
    {
        ConsoleView.Order(order);
        ConsoleView.OrderOutcome(result.StatusCode!.Value);
        lastOrderId = order.Id;
        Console.WriteLine($"(Dùng chức năng 4 và bấm Enter để tra cứu lại đơn {order.Id})");
        return;
    }

    ConsoleView.Error(result);
}

async Task GetOrderAsync()
{
    Console.Write(lastOrderId is null ? "Mã đơn: " : $"Mã đơn [{lastOrderId}]: ");
    var input = Console.ReadLine()?.Trim();
    Guid orderId;
    if (string.IsNullOrEmpty(input) && lastOrderId is { } last)
    {
        orderId = last;
    }
    else if (!Guid.TryParse(input, out orderId))
    {
        ConsoleView.WriteLineColored("Mã đơn không hợp lệ: cần dạng GUID, ví dụ 0193a1b2-0000-7000-8000-000000000000.", ConsoleColor.Red);
        return;
    }

    var result = await api.GetOrderAsync(orderId);
    if (result.IsSuccess)
    {
        ConsoleView.Order(result.Value!);
        return;
    }

    ConsoleView.Error(result);
}
