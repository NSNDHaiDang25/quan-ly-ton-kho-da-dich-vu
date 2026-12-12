using System.Globalization;
using System.Text;
using InventorySystem.Client;
using InventorySystem.Client.Api;
using InventorySystem.Client.Cli;

// Console client gọi Order API qua REST.
// - Không kèm tham số: menu tương tác.
// - Kèm tham số: chế độ dòng lệnh, chạy một lệnh rồi thoát (xem CliParser.Usage hoặc "Client help"), ví dụ
//     Client products
//     Client order create --customer "Nguyễn Văn A" --item P001:2 --item P002:1
//     Client order get <mã đơn>
// Cấu hình qua biến môi trường:
//   ORDER_API_URL              địa chỉ Order API (mặc định http://localhost:5020)
//   ORDER_API_TIMEOUT_SECONDS  thời gian chờ tối đa cho mỗi lời gọi (mặc định 15 giây)
Console.OutputEncoding = Encoding.UTF8;

// Phân tích tham số trước khi đọc cấu hình: lỗi cú pháp và "help" không phụ thuộc Order API.
CliCommand? command = null;
if (args.Length > 0)
{
    try
    {
        command = CliParser.Parse(args);
    }
    catch (CliUsageException ex)
    {
        Console.Error.WriteLine($"Lỗi: {ex.Message}");
        Console.Error.WriteLine("Xem hướng dẫn: Client help");
        return ExitCodes.Usage;
    }

    if (command is CliCommand.Help)
    {
        Console.WriteLine(CliParser.Usage);
        return ExitCodes.Success;
    }
}

var baseUrl = Environment.GetEnvironmentVariable("ORDER_API_URL") ?? "http://localhost:5020";
// Chỉ nhận http/https: "localhost:5020" (thiếu http://) vẫn là URI tuyệt đối với scheme "localhost",
// nhưng HttpClient sẽ ném ArgumentException khi gán BaseAddress.
if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri) || baseUri.Scheme is not ("http" or "https"))
{
    Console.Error.WriteLine($"ORDER_API_URL không hợp lệ: {baseUrl}");
    return ExitCodes.Usage;
}

var timeoutSeconds = int.TryParse(Environment.GetEnvironmentVariable("ORDER_API_TIMEOUT_SECONDS"),
    NumberStyles.Integer, CultureInfo.InvariantCulture, out var t) && t > 0 ? t : 15;

using var api = new OrderApiClient(baseUri, TimeSpan.FromSeconds(timeoutSeconds));

return command is null
    ? await new InteractiveMenu(api).RunAsync()
    : await new CliRunner(api).RunAsync(command);
