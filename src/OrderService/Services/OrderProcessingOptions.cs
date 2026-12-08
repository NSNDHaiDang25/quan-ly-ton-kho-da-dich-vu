namespace InventorySystem.OrderService.Services;

/// <summary>
/// Cấu hình xử lý lại đơn hàng khi Inventory Service gặp sự cố (mục "OrderProcessing" trong appsettings).
/// </summary>
public sealed class OrderProcessingOptions
{
    public const string SectionName = "OrderProcessing";

    /// <summary>Số lần gọi ReserveStock tối đa cho một đơn (lần đầu + các lần worker thử lại).</summary>
    public int MaxAttempts { get; set; } = 5;

    /// <summary>Thời gian chờ trước lần thử lại đầu tiên; các lần sau tăng dần theo số lần đã thử.</summary>
    public double RetryDelaySeconds { get; set; } = 10;

    /// <summary>Thời gian chờ tối đa giữa hai lần thử lại.</summary>
    public double MaxRetryDelaySeconds { get; set; } = 60;

    /// <summary>Chu kỳ worker quét các đơn cần xử lý lại.</summary>
    public double RecoveryIntervalSeconds { get; set; } = 10;

    /// <summary>Đơn Pending không được cập nhật quá thời gian này coi như bị bỏ dở (service dừng giữa chừng) và được xử lý lại.</summary>
    public double StalePendingSeconds { get; set; } = 60;

    /// <summary>Số đơn tối đa worker xử lý trong một lần quét.</summary>
    public int RecoveryBatchSize { get; set; } = 20;
}
