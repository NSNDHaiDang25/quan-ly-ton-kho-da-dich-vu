namespace InventorySystem.InventoryService.Correlation;

/// <summary>
/// Middleware Correlation ID của Inventory Service. gRPC metadata được gửi dưới dạng header HTTP/2, nên
/// middleware đọc được metadata x-correlation-id do Order Service gửi kèm mỗi lời gọi gRPC:
/// - Mở logging scope CorrelationId bao quanh toàn bộ lời gọi (kể cả log lỗi của framework gRPC),
///   nên log của Inventory lọc được theo cùng mã với request ở Order API.
/// - Trả lại mã trong metadata phản hồi (response header) x-correlation-id.
/// - Lời gọi không có mã (ví dụ gọi trực tiếp bằng grpcurl) hoặc mã không hợp lệ: sinh mã mới.
/// </summary>
public sealed class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
    /// <summary>Tên metadata/header (gRPC yêu cầu viết thường; header HTTP không phân biệt hoa thường).</summary>
    public const string MetadataKey = "x-correlation-id";

    /// <summary>Độ dài tối đa của mã nhận vào, khớp với Order Service.</summary>
    public const int MaxLength = 64;

    public async Task InvokeAsync(HttpContext context)
    {
        var incoming = context.Request.Headers[MetadataKey].ToString();
        var correlationId = IsValid(incoming) ? incoming : Guid.NewGuid().ToString("N");

        context.Response.OnStarting(() =>
        {
            context.Response.Headers[MetadataKey] = correlationId;
            return Task.CompletedTask;
        });

        using var scope = logger.BeginScope("CorrelationId:{CorrelationId}", correlationId);

        if (incoming.Length > 0 && correlationId != incoming)
        {
            logger.LogWarning("Metadata {Key} không hợp lệ (dài {Length} ký tự), dùng mã mới", MetadataKey, incoming.Length);
        }

        await next(context);
    }

    /// <summary>Chỉ nhận chữ, số và - _ . : (tối đa <see cref="MaxLength"/> ký tự), giống Order Service.</summary>
    public static bool IsValid(string? value)
        => !string.IsNullOrEmpty(value)
            && value.Length <= MaxLength
            && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':');
}
