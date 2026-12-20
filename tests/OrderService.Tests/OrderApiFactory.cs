using Grpc.Health.V1;
using InventorySystem.Contracts.Inventory;
using InventorySystem.OrderService.Data;
using InventorySystem.OrderService.Services;
using InventorySystem.OrderService.Tests.Fakes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace InventorySystem.OrderService.Tests;

/// <summary>
/// Chạy Order API trong bộ nhớ (TestServer) với cấu hình thật của Program.cs, chỉ thay:
/// - Order DB PostgreSQL → EF Core InMemory (không áp dụng migration khi khởi động);
/// - gRPC client tới Inventory → FakeInventoryGrpcClient, gRPC health client → FakeHealthClient;
/// - bỏ OrderRecoveryWorker để kết quả test không phụ thuộc chu kỳ quét nền.
/// </summary>
public sealed class OrderApiFactory : WebApplicationFactory<Program>
{
    private readonly string _dbName = TestDatabase.NewName("order-api");

    public FakeInventoryGrpcClient Inventory { get; } = new();

    public FakeHealthClient InventoryHealth { get; } = new();

    /// <summary>Đặt chuỗi kết nối để dùng Npgsql thật thay cho InMemory (ví dụ trỏ tới cổng không có PostgreSQL).</summary>
    public string? OrderDbConnectionString { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Môi trường riêng cho kiểm thử (không phải Development). Body JSON sai trả 400 ở mọi môi trường
        // vì Program.cs tắt RouteHandlerOptions.ThrowOnBadRequest; smoke-test.sh kiểm tra lại trên Docker (Development).
        builder.UseEnvironment("Testing");
        // Nguồn cấu hình thêm ở đây được nạp khi Program.cs gọi builder.Build(), sau appsettings.json nên ghi đè được;
        // Program.cs đọc Database:ApplyMigrationsOnStartup từ app.Configuration (sau Build) nên nhận giá trị này.
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:ApplyMigrationsOnStartup"] = "false",
        }));

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<OrderDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<OrderDbContext>>();
            services.AddDbContext<OrderDbContext>(options =>
            {
                if (OrderDbConnectionString is null)
                {
                    options.UseTestDatabase(_dbName);
                }
                else
                {
                    options.UseNpgsql(OrderDbConnectionString);
                }
            });

            services.RemoveAll<InventoryGrpc.InventoryGrpcClient>();
            services.AddSingleton<InventoryGrpc.InventoryGrpcClient>(Inventory);
            services.RemoveAll<Health.HealthClient>();
            services.AddSingleton<Health.HealthClient>(InventoryHealth);

            var workers = services
                .Where(d => d.ServiceType == typeof(IHostedService) && !d.IsKeyedService
                    && d.ImplementationType == typeof(OrderRecoveryWorker))
                .ToList();
            foreach (var worker in workers)
            {
                services.Remove(worker);
            }
        });
    }

    /// <summary>Mở DbContext tới Order DB trong bộ nhớ của factory để kiểm tra dữ liệu đã lưu.</summary>
    public OrderDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<OrderDbContext>();
        options.UseTestDatabase(_dbName);
        return new OrderDbContext(options.Options);
    }
}
