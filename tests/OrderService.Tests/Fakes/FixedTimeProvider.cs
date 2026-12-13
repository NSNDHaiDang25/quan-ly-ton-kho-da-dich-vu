namespace InventorySystem.OrderService.Tests.Fakes;

/// <summary>
/// Đồng hồ cố định cho test: OrderProcessor tính NextRetryAt/UpdatedAt theo TimeProvider,
/// nên test kiểm tra được chính xác thời điểm thử lại.
/// </summary>
public sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}
