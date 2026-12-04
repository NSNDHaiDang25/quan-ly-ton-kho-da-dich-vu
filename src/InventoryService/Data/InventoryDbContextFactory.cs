using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace InventorySystem.InventoryService.Data;

/// <summary>
/// Chỉ dùng lúc design-time cho lệnh dotnet ef (tạo migration, kiểm tra model) mà không cần khởi động cả service.
/// Lấy chuỗi kết nối từ biến môi trường ConnectionStrings__InventoryDb, nếu không có thì dùng giá trị local mặc định.
/// </summary>
public sealed class InventoryDbContextFactory : IDesignTimeDbContextFactory<InventoryDbContext>
{
    public InventoryDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__InventoryDb")
            ?? "Host=localhost;Port=5433;Database=inventory_db;Username=inventory;Password=inventory_pw";

        var options = new DbContextOptionsBuilder<InventoryDbContext>()
            .UseNpgsql(connectionString)
            .Options;

        return new InventoryDbContext(options);
    }
}
