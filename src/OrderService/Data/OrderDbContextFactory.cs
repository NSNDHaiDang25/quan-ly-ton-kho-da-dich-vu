using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace InventorySystem.OrderService.Data;

/// <summary>
/// Chỉ dùng lúc design-time cho lệnh dotnet ef (tạo migration, kiểm tra model) mà không cần khởi động cả service.
/// Lấy chuỗi kết nối từ biến môi trường ConnectionStrings__OrderDb, nếu không có thì dùng giá trị local mặc định.
/// </summary>
public sealed class OrderDbContextFactory : IDesignTimeDbContextFactory<OrderDbContext>
{
    public OrderDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__OrderDb")
            ?? "Host=localhost;Port=5434;Database=order_db;Username=order;Password=order_pw";

        var options = new DbContextOptionsBuilder<OrderDbContext>()
            .UseNpgsql(connectionString)
            .Options;

        return new OrderDbContext(options);
    }
}
