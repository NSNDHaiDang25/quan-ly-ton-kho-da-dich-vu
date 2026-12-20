using InventorySystem.Client.Api;
using InventorySystem.Client.Views;

namespace InventorySystem.Client.Cli;

/// <summary>
/// Thực thi một lệnh ở chế độ dòng lệnh (không tương tác): gọi Order API một lần, in kết quả rồi trả về mã thoát.
/// Dữ liệu (bảng tồn kho, thông tin đơn) in ra stdout; thông báo lỗi in ra stderr để không lẫn với dữ liệu
/// khi chuyển hướng output. Với <c>--json</c>, stdout là nguyên nội dung JSON Order API trả về.
/// </summary>
public sealed class CliRunner(OrderApiClient api)
{
    public async Task<int> RunAsync(CliCommand command) => command switch
    {
        CliCommand.Help => PrintHelp(),
        CliCommand.Health c => await HealthAsync(c),
        CliCommand.Products c => await ProductsAsync(c),
        CliCommand.CreateOrder c => await CreateOrderAsync(c),
        CliCommand.GetOrder c => await GetOrderAsync(c),
        _ => throw new ArgumentOutOfRangeException(nameof(command)),
    };

    private static int PrintHelp()
    {
        Console.WriteLine(CliParser.Usage);
        return ExitCodes.Success;
    }

    private async Task<int> HealthAsync(CliCommand.Health command)
    {
        var result = await api.GetHealthAsync();
        if (command.Json) return WriteJson(result);

        // /health trả 503 kèm nội dung khi Order DB không kết nối được: vẫn hiển thị, mã thoát 7.
        if (result.Value is { } health)
        {
            ConsoleView.Health(health);
            return ExitCodes.FromHttpStatus(result.StatusCode!.Value);
        }

        return WriteError(result);
    }

    private async Task<int> ProductsAsync(CliCommand.Products command)
    {
        var result = await api.GetProductsAsync();
        if (command.Json) return WriteJson(result);

        if (result.IsSuccess)
        {
            ConsoleView.Products(result.Value!);
            return ExitCodes.Success;
        }

        return WriteError(result);
    }

    private async Task<int> CreateOrderAsync(CliCommand.CreateOrder command)
    {
        var result = await api.CreateOrderAsync(new CreateOrderRequest(command.CustomerName, command.Items));
        if (command.Json) return WriteJson(result);

        // Đơn được lưu cả khi bị từ chối (409) hoặc Inventory không khả dụng (503): hiển thị đơn, mã thoát theo mã HTTP.
        if (result.Value is { } order)
        {
            ConsoleView.Order(order);
            ConsoleView.OrderOutcome(result.StatusCode!.Value, order);
            return ExitCodes.FromHttpStatus(result.StatusCode.Value);
        }

        return WriteError(result);
    }

    private async Task<int> GetOrderAsync(CliCommand.GetOrder command)
    {
        var result = await api.GetOrderAsync(command.OrderId);
        if (command.Json) return WriteJson(result);

        if (result.IsSuccess)
        {
            ConsoleView.Order(result.Value!);
            return ExitCodes.Success;
        }

        return WriteError(result);
    }

    /// <summary>In nguyên JSON phản hồi ra stdout (kể cả problem+json khi lỗi); không có phản hồi thì báo lỗi ra stderr.</summary>
    private static int WriteJson<T>(ApiResult<T> result) where T : class
    {
        if (!result.HasResponse)
        {
            Console.Error.WriteLine($"Lỗi kết nối: {result.TransportError}");
            return ExitCodes.ConnectionFailed;
        }

        Console.WriteLine(result.Body);
        return ExitCodes.FromHttpStatus(result.StatusCode!.Value);
    }

    /// <summary>In thông báo lỗi (cùng nội dung như menu tương tác) ra stderr và trả về mã thoát tương ứng.</summary>
    private static int WriteError<T>(ApiResult<T> result) where T : class
    {
        var stdout = Console.Out;
        Console.SetOut(Console.Error);
        try
        {
            ConsoleView.Error(result);
        }
        finally
        {
            Console.SetOut(stdout);
        }

        if (!result.HasResponse) return ExitCodes.ConnectionFailed;
        var code = ExitCodes.FromHttpStatus(result.StatusCode!.Value);
        // Mã 2xx nhưng không đọc được nội dung mong đợi vẫn là lỗi.
        return code == ExitCodes.Success ? ExitCodes.Error : code;
    }
}
