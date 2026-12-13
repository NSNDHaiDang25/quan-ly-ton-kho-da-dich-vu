using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;

namespace InventorySystem.OrderService.Tests.Fakes;

/// <summary>
/// Cấu hình Order DB trong bộ nhớ (EF Core InMemory) cho test. Mỗi test dùng tên CSDL riêng nên dữ liệu không lẫn nhau;
/// root dùng chung để EF Core không tạo thêm service provider nội bộ cho mỗi test.
/// InMemory không kiểm tra độ dài cột, ràng buộc CHECK hay xmin như PostgreSQL: các phần đó do kiểm thử Docker trong CI đảm nhận.
/// </summary>
public static class TestDatabase
{
    private static readonly InMemoryDatabaseRoot Root = new();

    public static string NewName(string prefix) => $"{prefix}-{Guid.NewGuid()}";

    public static DbContextOptionsBuilder UseTestDatabase(this DbContextOptionsBuilder options, string name)
        => options
            .UseInMemoryDatabase(name, Root)
            .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
}
