namespace InventorySystem.OrderService.Correlation;

/// <summary>
/// Correlation ID: mã theo dõi một luồng xử lý xuyên qua các service.
/// - Order API nhận/sinh mã ở header <see cref="HeaderName"/> (CorrelationIdMiddleware) và trả lại trong response.
/// - Mã được truyền sang Inventory qua gRPC metadata <see cref="MetadataKey"/> (CorrelationIdClientInterceptor).
/// - OrderRecoveryWorker sinh mã riêng cho mỗi lần xử lý lại một đơn.
/// Mã hiện tại lưu trong AsyncLocal nên đi theo luồng async (request HTTP hoặc vòng lặp của worker),
/// không lẫn giữa các request chạy song song.
/// </summary>
public static class CorrelationId
{
    public const string HeaderName = "X-Correlation-ID";

    /// <summary>Tên khoá trong gRPC metadata (bắt buộc viết thường).</summary>
    public const string MetadataKey = "x-correlation-id";

    /// <summary>Độ dài tối đa của mã nhận từ bên ngoài; mã dài hơn bị thay bằng mã mới.</summary>
    public const int MaxLength = 64;

    private static readonly AsyncLocal<string?> CurrentValue = new();

    /// <summary>Correlation ID của luồng xử lý hiện tại (null nếu chưa có).</summary>
    public static string? Current => CurrentValue.Value;

    /// <summary>Sinh mã mới (32 ký tự hex), có thể kèm tiền tố cho biết nguồn, ví dụ "worker".</summary>
    public static string New(string? prefix = null)
    {
        var id = Guid.NewGuid().ToString("N");
        return string.IsNullOrEmpty(prefix) ? id : $"{prefix}-{id}";
    }

    /// <summary>
    /// Chỉ nhận mã gồm chữ, số và các ký tự - _ . : (tối đa <see cref="MaxLength"/> ký tự),
    /// tránh đưa dữ liệu tuỳ ý từ client vào log và header gửi sang service khác.
    /// </summary>
    public static bool IsValid(string? value)
        => !string.IsNullOrEmpty(value)
            && value.Length <= MaxLength
            && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':');

    /// <summary>Đặt mã cho luồng hiện tại; Dispose trả lại mã trước đó.</summary>
    public static IDisposable Use(string correlationId)
    {
        var previous = CurrentValue.Value;
        CurrentValue.Value = correlationId;
        return new Restore(previous);
    }

    /// <summary>
    /// Mở logging scope gắn CorrelationId. Dùng message template để console log dạng simple in ra
    /// "CorrelationId:..." và log JSON có trường CorrelationId riêng.
    /// </summary>
    public static IDisposable? BeginScope(ILogger logger, string correlationId)
        => logger.BeginScope("CorrelationId:{CorrelationId}", correlationId);

    private sealed class Restore(string? previous) : IDisposable
    {
        public void Dispose() => CurrentValue.Value = previous;
    }
}
