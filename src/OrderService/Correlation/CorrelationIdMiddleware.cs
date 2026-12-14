namespace InventorySystem.OrderService.Correlation;

/// <summary>
/// Middleware Correlation ID của Order API:
/// - Đọc header X-Correlation-ID của request; thiếu hoặc không hợp lệ thì sinh mã mới.
/// - Trả mã trong header X-Correlation-ID của mọi response (kể cả 400/404/500; lỗi 500 do
///   UseExceptionHandler đặt sau middleware này xử lý, xem Program.cs).
/// - Đặt mã làm CorrelationId.Current (để gửi sang Inventory qua gRPC metadata) và mở logging scope,
///   nên mọi log trong request đều có CorrelationId.
/// </summary>
public sealed class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var incoming = context.Request.Headers[CorrelationId.HeaderName].ToString();
        var correlationId = CorrelationId.IsValid(incoming) ? incoming : CorrelationId.New();

        // Đặt header lúc response bắt đầu gửi: trình xử lý lỗi có thể xoá header đã đặt trước đó.
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[CorrelationId.HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        using var current = CorrelationId.Use(correlationId);
        using var scope = CorrelationId.BeginScope(logger, correlationId);

        if (incoming.Length > 0 && correlationId != incoming)
        {
            // Không ghi lại giá trị client gửi để tránh đưa dữ liệu tuỳ ý vào log.
            logger.LogWarning("Header {Header} không hợp lệ (dài {Length} ký tự), dùng mã mới", CorrelationId.HeaderName, incoming.Length);
        }

        await next(context);
    }
}
