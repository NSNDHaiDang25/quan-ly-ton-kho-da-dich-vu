using System.Text.Encodings.Web;
using Microsoft.Extensions.Logging.Console;

namespace InventorySystem.InventoryService.Logging;

/// <summary>
/// Cấu hình cho console log dạng JSON (bật bằng Logging:Console:FormatterName = json, trong Docker Compose là LOG_FORMAT=json).
/// Mỗi dòng log là một đối tượng JSON; tham số của message template và của logging scope (OrderId, CorrelationId...)
/// thành trường riêng nên lọc được bằng jq hoặc công cụ gom log. Không ảnh hưởng tới dạng simple mặc định.
/// </summary>
public static class JsonConsoleLogExtensions
{
    /// <summary>
    /// Tuỳ chọn riêng của dạng JSON. Mục Logging:Console:FormatterOptions dùng chung cho mọi formatter và đang đặt thời gian
    /// ngắn gọn cho dạng simple (giờ địa phương, không có ngày); log JSON cần thời gian đầy đủ để sắp xếp và ghép log hai service.
    /// </summary>
    public const string OptionsSection = "Logging:Console:JsonFormatterOptions";

    public static IServiceCollection ConfigureJsonConsoleLog(this IServiceCollection services, IConfiguration configuration)
        => services.PostConfigure<JsonConsoleFormatterOptions>(options =>
        {
            configuration.GetSection(OptionsSection).Bind(options);

            // Mặc định System.Text.Json đổi chữ có dấu thành \uXXXX: log tiếng Việt không đọc và không grep được.
            // Encoder này vẫn escape dấu nháy và ký tự điều khiển nên mỗi dòng log luôn là JSON hợp lệ, không xuống dòng.
            options.JsonWriterOptions = options.JsonWriterOptions with { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        });
}
