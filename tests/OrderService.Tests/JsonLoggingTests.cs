using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Grpc.Core;
using InventorySystem.OrderService.Correlation;
using InventorySystem.OrderService.Tests.Fakes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;

namespace InventorySystem.OrderService.Tests;

/// <summary>
/// Kiểm thử log JSON của Order Service: mọi dòng log trong luồng xử lý đơn có trường OrderId và CorrelationId
/// (nằm trong Scopes), thời gian đầy đủ theo UTC, giữ nguyên chữ tiếng Việt và mỗi bản ghi chỉ chiếm một dòng.
/// </summary>
public sealed class JsonLoggingTests : IDisposable
{
    private const string ValidOrder = """{"customerName":"Khách test","items":[{"productId":"P001","quantity":2}]}""";

    private readonly OrderApiFactory _factory = new();
    private readonly WebApplicationFactory<Program> _loggingFactory;
    private readonly HttpClient _client;

    public JsonLoggingTests()
    {
        _loggingFactory = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(sp => new JsonLogCapture(
                sp.GetServices<ConsoleFormatter>().Single(f => f.Name == ConsoleFormatterNames.Json)));
            services.AddSingleton<ILoggerProvider>(sp => sp.GetRequiredService<JsonLogCapture>());
        }));
        _client = _loggingFactory.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _loggingFactory.Dispose();
        _factory.Dispose();
    }

    private string[] Lines => [.. _loggingFactory.Services.GetRequiredService<JsonLogCapture>().Lines];

    private async Task<(HttpStatusCode Status, string Body)> CreateOrderAsync(string correlationId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/orders");
        request.Headers.Add(CorrelationId.HeaderName, correlationId);
        request.Content = new StringContent(ValidOrder, Encoding.UTF8, "application/json");
        using var response = await _client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Các dòng log của luồng xử lý đơn (OrderProcessor, InventoryClient).</summary>
    private List<JsonNode> OrderFlowEntries()
        => Lines
            .Select(line => JsonNode.Parse(line)!)
            .Where(entry => entry["Category"]!.ToString().StartsWith("InventorySystem.OrderService.Services.", StringComparison.Ordinal))
            .ToList();

    [Fact]
    public async Task Moi_dong_log_xu_ly_don_co_OrderId_va_CorrelationId()
    {
        var (status, body) = await CreateOrderAsync("log-json-1");
        Assert.Equal(HttpStatusCode.Created, status);
        var orderId = JsonNode.Parse(body)!["id"]!.ToString();

        var entries = OrderFlowEntries();

        Assert.NotEmpty(entries);
        Assert.All(entries, entry =>
        {
            Assert.Equal(orderId, JsonLogCapture.ScopeValue(entry, "OrderId"));
            Assert.Equal("log-json-1", JsonLogCapture.ScopeValue(entry, "CorrelationId"));
        });
        Assert.Contains(entries, entry => entry["State"]?["Status"]?.ToString() == "Confirmed");
    }

    [Fact]
    public async Task Don_Failed_co_truong_NextRetryAt_trong_log()
    {
        _factory.Inventory.OnReserve = _ => throw FakeInventoryGrpcClient.Error(StatusCode.Unavailable);

        var (status, _) = await CreateOrderAsync("log-json-2");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);

        var failed = Assert.Single(OrderFlowEntries(), entry => entry["State"]?["Status"]?.ToString() == "Failed");
        var nextRetryAt = failed["State"]!["NextRetryAt"];
        Assert.NotNull(nextRetryAt);
        // Dạng ISO 8601 như Order API trả về, so sánh và sắp xếp được theo chuỗi.
        Assert.True(DateTimeOffset.TryParseExact(
            nextRetryAt.ToString(), "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out _), nextRetryAt.ToString());
    }

    [Fact]
    public async Task Thoi_gian_theo_UTC_day_du_va_giu_nguyen_chu_tieng_Viet()
    {
        await CreateOrderAsync("log-json-3");

        Assert.Contains(Lines, line => line.Contains("Đã lưu đơn", StringComparison.Ordinal));
        Assert.All(OrderFlowEntries(), entry =>
        {
            var timestamp = DateTimeOffset.ParseExact(
                entry["Timestamp"]!.ToString(), "yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture);
            Assert.Equal(TimeSpan.Zero, timestamp.Offset);
            Assert.InRange(timestamp, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(1));
        });
    }

    [Fact]
    public async Task Log_loi_kem_exception_van_la_mot_dong_JSON_va_co_CorrelationId()
    {
        _factory.Inventory.OnReserve = _ => throw new InvalidOperationException("lỗi giả lập\nnhiều dòng");

        var (status, _) = await CreateOrderAsync("log-json-4");
        Assert.Equal(HttpStatusCode.InternalServerError, status);

        var line = Assert.Single(Lines, l => l.Contains("ExceptionHandlerMiddleware\"", StringComparison.Ordinal)
            && l.Contains("lỗi giả lập", StringComparison.Ordinal));
        Assert.DoesNotContain('\n', line.TrimEnd());
        var entry = JsonNode.Parse(line)!;
        Assert.Equal("Error", entry["LogLevel"]!.ToString());
        Assert.Contains("InvalidOperationException", entry["Exception"]!.ToString());
        Assert.Equal("log-json-4", JsonLogCapture.ScopeValue(entry, "CorrelationId"));
    }
}
