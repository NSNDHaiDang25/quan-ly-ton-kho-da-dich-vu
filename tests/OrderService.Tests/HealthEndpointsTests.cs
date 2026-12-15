using System.Net;
using System.Text.Json;
using Grpc.Core;
using Grpc.Health.V1;
using InventorySystem.OrderService.Tests.Fakes;

namespace InventorySystem.OrderService.Tests;

/// <summary>
/// Kiểm thử /health/live, /health/ready, /health của Order API: mất Order DB → 503, mất Inventory → Degraded (200),
/// live không phụ thuộc thành phần nào, /health giữ dạng JSON cũ.
/// </summary>
public sealed class HealthEndpointsTests
{
    /// <summary>Cổng 1 không có PostgreSQL: kết nối bị từ chối ngay, giống lúc Order DB dừng.</summary>
    private const string UnreachableDb = "Host=127.0.0.1;Port=1;Database=x;Username=x;Password=x;Timeout=2";

    private static async Task<(HttpStatusCode Code, JsonElement Body)> GetAsync(OrderApiFactory factory, string path)
    {
        using var client = factory.CreateClient();
        using var response = await client.GetAsync(path);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (response.StatusCode, doc.RootElement.Clone());
    }

    private static JsonElement Check(JsonElement body, string name)
        => Assert.Single(body.GetProperty("checks").EnumerateArray(), c => c.GetProperty("name").GetString() == name);

    private static string? Status(JsonElement element) => element.GetProperty("status").GetString();

    [Fact]
    public async Task Ready_moi_thanh_phan_hoat_dong_200_Healthy()
    {
        using var factory = new OrderApiFactory();

        var (code, body) = await GetAsync(factory, "/health/ready");

        Assert.Equal(HttpStatusCode.OK, code);
        Assert.Equal("order-service", body.GetProperty("service").GetString());
        Assert.Equal("Healthy", Status(body));
        Assert.Equal(2, body.GetProperty("checks").GetArrayLength());
        Assert.Equal("Healthy", Status(Check(body, "order-db")));
        Assert.Equal("Healthy", Status(Check(body, "inventory-service")));
    }

    [Theory]
    [InlineData(StatusCode.Unavailable, "Unavailable")]
    [InlineData(StatusCode.Unimplemented, "Unimplemented")]
    [InlineData(StatusCode.Cancelled, "không phản hồi trong 3 giây")]
    [InlineData(StatusCode.DeadlineExceeded, "không phản hồi trong 3 giây")]
    public async Task Ready_khong_goi_duoc_Inventory_van_200_Degraded(StatusCode error, string expectedDescription)
    {
        using var factory = new OrderApiFactory();
        factory.InventoryHealth.OnCheck = () => throw FakeInventoryGrpcClient.Error(error);

        var (code, body) = await GetAsync(factory, "/health/ready");

        Assert.Equal(HttpStatusCode.OK, code);
        Assert.Equal("Degraded", Status(body));
        Assert.Equal("Healthy", Status(Check(body, "order-db")));
        var inventory = Check(body, "inventory-service");
        Assert.Equal("Degraded", Status(inventory));
        Assert.Contains(expectedDescription, inventory.GetProperty("description").GetString());
    }

    [Fact]
    public async Task Ready_Inventory_bao_NotServing_thi_Degraded()
    {
        using var factory = new OrderApiFactory();
        factory.InventoryHealth.OnCheck = () => new HealthCheckResponse
        {
            Status = HealthCheckResponse.Types.ServingStatus.NotServing,
        };

        var (code, body) = await GetAsync(factory, "/health/ready");

        Assert.Equal(HttpStatusCode.OK, code);
        Assert.Equal("Degraded", Status(body));
        Assert.Contains("chưa sẵn sàng", Check(body, "inventory-service").GetProperty("description").GetString());
    }

    [Fact]
    public async Task Ready_mat_Order_DB_503_Unhealthy()
    {
        using var factory = new OrderApiFactory { OrderDbConnectionString = UnreachableDb };

        var (code, body) = await GetAsync(factory, "/health/ready");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, code);
        Assert.Equal("Unhealthy", Status(body));
        Assert.Equal("Unhealthy", Status(Check(body, "order-db")));
        Assert.Equal("Healthy", Status(Check(body, "inventory-service")));
    }

    [Fact]
    public async Task Live_van_200_khi_mat_ca_Order_DB_va_Inventory_va_khong_goi_phu_thuoc()
    {
        using var factory = new OrderApiFactory { OrderDbConnectionString = UnreachableDb };
        factory.InventoryHealth.OnCheck = () => throw FakeInventoryGrpcClient.Error(StatusCode.Unavailable);

        var (code, body) = await GetAsync(factory, "/health/live");

        Assert.Equal(HttpStatusCode.OK, code);
        Assert.Equal("Healthy", Status(body));
        Assert.Equal(0, body.GetProperty("checks").GetArrayLength());
        Assert.Equal(0, factory.InventoryHealth.CheckCount);
    }

    [Fact]
    public async Task Health_giu_dang_JSON_cu_va_khong_phu_thuoc_Inventory()
    {
        using var factory = new OrderApiFactory();
        factory.InventoryHealth.OnCheck = () => throw FakeInventoryGrpcClient.Error(StatusCode.Unavailable);

        var (code, body) = await GetAsync(factory, "/health");

        Assert.Equal(HttpStatusCode.OK, code);
        Assert.Equal(new[] { "service", "status", "database", "time" }, body.EnumerateObject().Select(p => p.Name));
        Assert.Equal("order-service", body.GetProperty("service").GetString());
        Assert.Equal("Healthy", Status(body));
        Assert.Equal("Connected", body.GetProperty("database").GetString());
        Assert.Equal(0, factory.InventoryHealth.CheckCount);
    }

    [Fact]
    public async Task Health_mat_Order_DB_503_Unreachable()
    {
        using var factory = new OrderApiFactory { OrderDbConnectionString = UnreachableDb };

        var (code, body) = await GetAsync(factory, "/health");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, code);
        Assert.Equal("Unhealthy", Status(body));
        Assert.Equal("Unreachable", body.GetProperty("database").GetString());
    }
}
