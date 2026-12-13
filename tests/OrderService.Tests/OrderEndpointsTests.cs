using System.Net;
using System.Text;
using System.Text.Json;
using Grpc.Core;
using InventorySystem.Contracts.Inventory;
using InventorySystem.OrderService.Tests.Fakes;
using Microsoft.EntityFrameworkCore;

namespace InventorySystem.OrderService.Tests;

/// <summary>
/// Kiểm thử Order API qua HTTP (WebApplicationFactory): kiểm tra dữ liệu POST /orders, mã trả về theo trạng thái đơn
/// (201/409/503), GET /orders/{id} và GET /products khi Inventory lỗi.
/// </summary>
public sealed class OrderEndpointsTests : IDisposable
{
    private const string ValidOrder = """{"customerName":"Khách test","items":[{"productId":"P001","quantity":2}]}""";

    private readonly OrderApiFactory _factory = new();
    private readonly HttpClient _client;

    public OrderEndpointsTests()
    {
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private Task<HttpResponseMessage> PostOrderAsync(string json, string mediaType = "application/json")
        => _client.PostAsync("/orders", new StringContent(json, Encoding.UTF8, mediaType));

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    private async Task<int> CountOrdersAsync()
    {
        await using var db = _factory.CreateDbContext();
        return await db.Orders.CountAsync();
    }

    /// <summary>Đơn có <paramref name="count"/> dòng hàng, mỗi dòng một sản phẩm khác nhau.</summary>
    private static string OrderWithLines(int count)
        => """{"customerName":"Khách test","items":["""
            + string.Join(",", Enumerable.Range(1, count).Select(i => $$"""{"productId":"P{{i:000}}","quantity":1}"""))
            + "]}";

    public static TheoryData<string, string> InvalidOrders => new()
    {
        { "null", "body" },
        { """{"items":[{"productId":"P001","quantity":1}]}""", "customerName" },
        { """{"customerName":"   ","items":[{"productId":"P001","quantity":1}]}""", "customerName" },
        { $$"""{"customerName":"{{new string('a', 201)}}","items":[{"productId":"P001","quantity":1}]}""", "customerName" },
        { """{"customerName":"A"}""", "items" },
        { """{"customerName":"A","items":[]}""", "items" },
        { OrderWithLines(51), "items" },
        { """{"customerName":"A","items":[null]}""", "items[0]" },
        { """{"customerName":"A","items":[{"productId":"P001","quantity":1},null]}""", "items[1]" },
        { """{"customerName":"A","items":[{"productId":"","quantity":1}]}""", "items[0].productId" },
        { """{"customerName":"A","items":[{"quantity":1}]}""", "items[0].productId" },
        { $$"""{"customerName":"A","items":[{"productId":"{{new string('P', 33)}}","quantity":1}]}""", "items[0].productId" },
        { """{"customerName":"A","items":[{"productId":"P001","quantity":0}]}""", "items[0].quantity" },
        { """{"customerName":"A","items":[{"productId":"P001","quantity":-1}]}""", "items[0].quantity" },
        { """{"customerName":"A","items":[{"productId":"P001","quantity":10001}]}""", "items[0].quantity" },
    };

    [Theory]
    [MemberData(nameof(InvalidOrders))]
    public async Task PostOrders_DuLieuSai_400ChiRaTruongSai_KhongTaoDon(string json, string errorField)
    {
        var response = await PostOrderAsync(json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.True(body.GetProperty("errors").TryGetProperty(errorField, out _),
            $"Thiếu lỗi cho trường '{errorField}': {body}");
        Assert.Empty(_factory.Inventory.ReserveCalls);
        Assert.Equal(0, await CountOrdersAsync());
    }

    [Fact]
    public async Task PostOrders_50DongHang_HopLe()
    {
        var response = await PostOrderAsync(OrderWithLines(50));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(50, Assert.Single(_factory.Inventory.ReserveCalls).Items.Count);
    }

    [Theory]
    [InlineData("""{"customerName":""")]
    [InlineData("""{"customerName":"A","items":[{"productId":"P001","quantity":"hai"}]}""")]
    public async Task PostOrders_JsonSai_400(string json)
    {
        var response = await PostOrderAsync(json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountOrdersAsync());
    }

    [Fact]
    public async Task PostOrders_KhongPhaiJson_415()
    {
        var response = await PostOrderAsync(ValidOrder, "text/plain");

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal(0, await CountOrdersAsync());
    }

    [Fact]
    public async Task PostOrders_GiuDuocHang_201VaTraCuuDuocDon()
    {
        var response = await PostOrderAsync(ValidOrder);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await ReadJsonAsync(response);
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal($"/orders/{id}", response.Headers.Location?.ToString());
        Assert.Equal("Confirmed", created.GetProperty("status").GetString());
        Assert.Equal(FakeInventoryGrpcClient.DefaultReservationId, created.GetProperty("reservationId").GetString());

        var get = await _client.GetAsync($"/orders/{id}");

        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        var order = await ReadJsonAsync(get);
        Assert.Equal("Confirmed", order.GetProperty("status").GetString());
        Assert.Equal("Khách test", order.GetProperty("customerName").GetString());
        var item = Assert.Single(order.GetProperty("items").EnumerateArray());
        Assert.Equal("P001", item.GetProperty("productId").GetString());
        Assert.Equal(2, item.GetProperty("quantity").GetInt32());
    }

    [Fact]
    public async Task PostOrders_ThieuHang_409DonRejected()
    {
        _factory.Inventory.OnReserve = _ => new ReserveStockReply
        {
            Success = false,
            Shortages = { new StockShortage { ProductId = "P001", Requested = 2, Available = 1 } },
        };

        var response = await PostOrderAsync(ValidOrder);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal("Rejected", body.GetProperty("status").GetString());
        Assert.Equal("Không đủ hàng: P001 (đặt 2, còn 1)", body.GetProperty("reason").GetString());
        Assert.Equal(1, await CountOrdersAsync());
    }

    [Theory]
    [InlineData(StatusCode.Unavailable)]
    [InlineData(StatusCode.DeadlineExceeded)]
    [InlineData(StatusCode.Unknown)]
    [InlineData(StatusCode.Internal)]
    public async Task PostOrders_InventoryLoi_503DonFailedVanLuuVaHenThuLai(StatusCode code)
    {
        _factory.Inventory.OnReserve = _ => throw FakeInventoryGrpcClient.Error(code);

        var response = await PostOrderAsync(ValidOrder);

        // Kể cả Unknown/Internal cũng trả 503 kèm đơn Failed, không phải 500.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal("Failed", body.GetProperty("status").GetString());
        Assert.Equal(1, body.GetProperty("processingAttempts").GetInt32());
        Assert.NotEqual(JsonValueKind.Null, body.GetProperty("nextRetryAt").ValueKind);

        var get = await _client.GetAsync($"/orders/{body.GetProperty("id").GetGuid()}");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal("Failed", (await ReadJsonAsync(get)).GetProperty("status").GetString());
    }

    [Theory]
    [InlineData("/orders/0199a1b2-0000-7000-8000-000000000000")]
    [InlineData("/orders/khong-phai-guid")]
    public async Task GetOrder_KhongTonTai_404(string path)
    {
        var response = await _client.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetProducts_TraVeDanhSachTuInventory()
    {
        _factory.Inventory.OnGetProducts = () => new GetProductsReply
        {
            Products =
            {
                new Product { Id = "P001", Sku = "SKU-001", Name = "Bàn phím", AvailableQuantity = 7, ReservedQuantity = 3 },
            },
        };

        var response = await _client.GetAsync("/products");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var product = Assert.Single((await ReadJsonAsync(response)).EnumerateArray());
        Assert.Equal("P001", product.GetProperty("id").GetString());
        Assert.Equal(7, product.GetProperty("availableQuantity").GetInt32());
        Assert.Equal(3, product.GetProperty("reservedQuantity").GetInt32());
    }

    [Theory]
    [InlineData(StatusCode.Unavailable)]
    [InlineData(StatusCode.DeadlineExceeded)]
    [InlineData(StatusCode.Internal)]
    public async Task GetProducts_InventoryLoi_503(StatusCode code)
    {
        _factory.Inventory.OnGetProducts = () => throw FakeInventoryGrpcClient.Error(code);

        var response = await _client.GetAsync("/products");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }
}
