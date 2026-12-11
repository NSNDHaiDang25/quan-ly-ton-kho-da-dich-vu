using System.Globalization;
using System.Text;
using InventorySystem.Client;
using InventorySystem.Client.Api;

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

return await new InteractiveMenu(api).RunAsync();
