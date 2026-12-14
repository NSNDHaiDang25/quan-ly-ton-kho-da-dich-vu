using System.Net;
using System.Text;
using Grpc.Core;
using Grpc.Core.Interceptors;
using InventorySystem.Contracts.Inventory;
using InventorySystem.OrderService.Correlation;

namespace InventorySystem.OrderService.Tests;

/// <summary>
/// Kiểm thử Correlation ID của Order API: header X-Correlation-ID được nhận/sinh và trả lại trong response,
/// có hiệu lực (CorrelationId.Current) lúc gọi Inventory, và interceptor gRPC đưa mã vào metadata.
/// </summary>
public sealed class CorrelationIdTests : IDisposable
{
    private const string ValidOrder = """{"customerName":"Khách test","items":[{"productId":"P001","quantity":2}]}""";

    private readonly OrderApiFactory _factory = new();
    private readonly HttpClient _client;

    public CorrelationIdTests()
    {
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private static string? ResponseCorrelationId(HttpResponseMessage response)
        => response.Headers.TryGetValues(CorrelationId.HeaderName, out var values) ? values.Single() : null;

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string? correlationId, string? json = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (correlationId is not null)
        {
            request.Headers.TryAddWithoutValidation(CorrelationId.HeaderName, correlationId);
        }

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return _client.SendAsync(request);
    }

    [Fact]
    public async Task Request_co_header_hop_le_thi_response_tra_lai_dung_ma()
    {
        using var response = await SendAsync(HttpMethod.Get, $"/orders/{Guid.NewGuid()}", "demo-123_abc.X:1");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("demo-123_abc.X:1", ResponseCorrelationId(response));
    }

    [Fact]
    public async Task Request_khong_co_header_thi_sinh_ma_moi_32_ky_tu_hex()
    {
        using var response = await SendAsync(HttpMethod.Get, $"/orders/{Guid.NewGuid()}", correlationId: null);

        var id = ResponseCorrelationId(response);
        Assert.NotNull(id);
        Assert.Matches("^[0-9a-f]{32}$", id);
    }

    [Fact]
    public async Task Hai_request_khong_co_header_nhan_hai_ma_khac_nhau()
    {
        using var first = await SendAsync(HttpMethod.Get, $"/orders/{Guid.NewGuid()}", correlationId: null);
        using var second = await SendAsync(HttpMethod.Get, $"/orders/{Guid.NewGuid()}", correlationId: null);

        Assert.NotEqual(ResponseCorrelationId(first), ResponseCorrelationId(second));
    }

    public static TheoryData<string> InvalidIds => new()
    {
        "co khoang trang",
        "a/b",
        "a;b",
        new string('a', CorrelationId.MaxLength + 1),
    };

    [Theory]
    [MemberData(nameof(InvalidIds))]
    public async Task Header_khong_hop_le_bi_thay_bang_ma_moi(string invalid)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/orders/{Guid.NewGuid()}", invalid);

        var id = ResponseCorrelationId(response);
        Assert.NotNull(id);
        Assert.NotEqual(invalid, id);
        Assert.Matches("^[0-9a-f]{32}$", id);
    }

    [Fact]
    public async Task Header_dai_dung_gioi_han_van_duoc_nhan()
    {
        var id = new string('b', CorrelationId.MaxLength);

        using var response = await SendAsync(HttpMethod.Get, $"/orders/{Guid.NewGuid()}", id);

        Assert.Equal(id, ResponseCorrelationId(response));
    }

    [Fact]
    public async Task Tao_don_thanh_cong_tra_ma_va_ma_co_hieu_luc_khi_goi_Inventory()
    {
        string? seenByInventory = null;
        _factory.Inventory.OnReserve = _ =>
        {
            seenByInventory = CorrelationId.Current;
            return new ReserveStockReply { Success = true, ReservationId = "RES-1" };
        };

        using var response = await SendAsync(HttpMethod.Post, "/orders", "tao-don-1", ValidOrder);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("tao-don-1", ResponseCorrelationId(response));
        Assert.Equal("tao-don-1", seenByInventory);
    }

    [Fact]
    public async Task Du_lieu_sai_400_van_co_header()
    {
        using var response = await SendAsync(HttpMethod.Post, "/orders", "don-sai-1", """{"customerName":"","items":[]}""");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("don-sai-1", ResponseCorrelationId(response));
    }

    [Fact]
    public async Task Loi_khong_luong_truoc_tra_500_van_co_header()
    {
        // Lỗi không phải RpcException khi gọi Inventory: OrderProcessor không bắt, lỗi đi tới UseExceptionHandler.
        _factory.Inventory.OnReserve = _ => throw new InvalidOperationException("lỗi giả lập ngoài gRPC");

        using var response = await SendAsync(HttpMethod.Post, "/orders", "loi-500", ValidOrder);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("loi-500", ResponseCorrelationId(response));
    }

    [Fact]
    public void Use_tra_lai_ma_truoc_do_khi_Dispose()
    {
        var before = CorrelationId.Current;
        using (CorrelationId.Use("ngoai"))
        {
            using (CorrelationId.Use("trong"))
            {
                Assert.Equal("trong", CorrelationId.Current);
            }

            Assert.Equal("ngoai", CorrelationId.Current);
        }

        Assert.Equal(before, CorrelationId.Current);
    }

    [Fact]
    public void New_co_tien_to_cho_worker()
    {
        var id = CorrelationId.New("worker");

        Assert.Matches("^worker-[0-9a-f]{32}$", id);
        Assert.True(CorrelationId.IsValid(id));
    }

    // ---- Interceptor gRPC client ----

    private static readonly Marshaller<string> StringMarshaller =
        Marshallers.Create<string>(s => Encoding.UTF8.GetBytes(s), b => Encoding.UTF8.GetString(b));

    private static readonly Method<string, string> TestMethod =
        new(MethodType.Unary, "test.Service", "Call", StringMarshaller, StringMarshaller);

    /// <summary>Gọi interceptor với CallOptions cho trước, trả về metadata mà lời gọi thật sẽ nhận.</summary>
    private static Metadata? InterceptHeaders(CallOptions options)
    {
        Metadata? captured = null;
        var interceptor = new CorrelationIdClientInterceptor();
        var context = new ClientInterceptorContext<string, string>(TestMethod, null, options);

        using var call = interceptor.AsyncUnaryCall("req", context, (_, ctx) =>
        {
            captured = ctx.Options.Headers;
            return new AsyncUnaryCall<string>(
                Task.FromResult("ok"),
                Task.FromResult(new Metadata()),
                () => Status.DefaultSuccess,
                () => new Metadata(),
                () => { });
        });

        return captured;
    }

    [Fact]
    public void Interceptor_them_metadata_x_correlation_id_khi_co_ma_hien_tai()
    {
        using var _ = CorrelationId.Use("grpc-1");

        var headers = InterceptHeaders(new CallOptions());

        Assert.NotNull(headers);
        Assert.Equal("grpc-1", headers.Get(CorrelationId.MetadataKey)?.Value);
    }

    [Fact]
    public void Interceptor_khong_them_gi_khi_chua_co_ma()
    {
        var headers = InterceptHeaders(new CallOptions());

        Assert.Null(headers);
    }

    [Fact]
    public void Interceptor_giu_metadata_san_co_va_khong_sua_metadata_cua_noi_goi()
    {
        using var _ = CorrelationId.Use("grpc-2");
        var original = new Metadata { { "x-khac", "1" } };

        var headers = InterceptHeaders(new CallOptions(headers: original));

        Assert.NotNull(headers);
        Assert.Equal("1", headers.Get("x-khac")?.Value);
        Assert.Equal("grpc-2", headers.Get(CorrelationId.MetadataKey)?.Value);
        Assert.Single(original);
    }

    [Fact]
    public void Interceptor_khong_ghi_de_ma_da_dat_san_trong_loi_goi()
    {
        using var _ = CorrelationId.Use("grpc-3");
        var original = new Metadata { { CorrelationId.MetadataKey, "tu-dat" } };

        var headers = InterceptHeaders(new CallOptions(headers: original));

        Assert.NotNull(headers);
        Assert.Single(headers);
        Assert.Equal("tu-dat", headers.Get(CorrelationId.MetadataKey)?.Value);
    }
}
