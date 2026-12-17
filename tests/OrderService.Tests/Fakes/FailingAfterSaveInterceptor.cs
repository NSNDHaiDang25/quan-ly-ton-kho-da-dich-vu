using Microsoft.EntityFrameworkCore.Diagnostics;

namespace InventorySystem.OrderService.Tests.Fakes;

/// <summary>
/// Giả lập mất kết nối Order DB sau khi dữ liệu đã được ghi: lần SaveChanges thứ <paramref name="failOnCall"/>
/// (đếm từ 1) ghi thành công rồi mới ném ngoại lệ.
/// </summary>
public sealed class FailingAfterSaveInterceptor(int failOnCall, Func<Exception> error) : SaveChangesInterceptor
{
    private int _calls;

    public override ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (Interlocked.Increment(ref _calls) == failOnCall)
        {
            throw error();
        }

        return base.SavedChangesAsync(eventData, result, cancellationToken);
    }
}
