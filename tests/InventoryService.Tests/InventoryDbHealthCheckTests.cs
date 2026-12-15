using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using InventorySystem.InventoryService.Data;
using InventorySystem.InventoryService.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace InventorySystem.InventoryService.Tests;

/// <summary>Kiểm thử health check của Inventory khi không kết nối được Inventory DB và khi cấu hình sai.</summary>
public sealed class InventoryDbHealthCheckTests
{
    /// <summary>Cổng 1 không có PostgreSQL: kết nối bị từ chối ngay, giống lúc Inventory DB dừng.</summary>
    private const int ClosedPort = 1;

    private static ServiceProvider BuildServices(string timeoutSeconds, int port = ClosedPort)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["HealthChecks:TimeoutSeconds"] = timeoutSeconds })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<InventoryDbContext>(o =>
            o.UseNpgsql($"Host=127.0.0.1;Port={port};Database=x;Username=x;Password=x;Timeout=15"));
        services.AddInventoryHealthChecks(configuration);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Mat_Inventory_DB_thi_Unhealthy()
    {
        await using var provider = BuildServices("3");

        var report = await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync();

        Assert.Equal(HealthStatus.Unhealthy, report.Status);
        var entry = Assert.Single(report.Entries);
        Assert.Equal(HealthCheckExtensions.DatabaseCheck, entry.Key);
        Assert.Equal("Không kết nối được Inventory DB", entry.Value.Description);
    }

    [Fact]
    public async Task Inventory_DB_treo_thi_Unhealthy_trong_thoi_gian_gioi_han()
    {
        // Cổng nhận kết nối TCP nhưng không bao giờ trả lời, giống PostgreSQL bị treo.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        await using var provider = BuildServices("1", ((IPEndPoint)listener.LocalEndpoint).Port);

        var started = Stopwatch.GetTimestamp();
        var report = await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync();

        Assert.Equal(HealthStatus.Unhealthy, report.Status);
        Assert.InRange(Stopwatch.GetElapsedTime(started).TotalSeconds, 0.5, 8);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    public void Timeout_khong_duong_thi_bao_loi_cau_hinh(string timeoutSeconds)
    {
        Assert.Throws<InvalidOperationException>(() => BuildServices(timeoutSeconds));
    }
}
