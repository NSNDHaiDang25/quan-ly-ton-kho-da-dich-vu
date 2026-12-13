using Microsoft.EntityFrameworkCore.Diagnostics;

namespace InventorySystem.OrderService.Tests.Fakes;

/// <summary>
/// Giả lập Order DB lỗi: ném ngoại lệ ở lần SaveChanges thứ <paramref name="failOnCall"/> (đếm từ 1).
/// Dùng để kiểm tra bù trừ ReleaseStock khi đã giữ hàng mà không lưu được đơn.
/// </summary>
public sealed class FailingSaveChangesInterceptor(int failOnCall, Func<Exception> error) : SaveChangesInterceptor
{
    private int _calls;

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (Interlocked.Increment(ref _calls) == failOnCall)
        {
            throw error();
        }

        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }
}
