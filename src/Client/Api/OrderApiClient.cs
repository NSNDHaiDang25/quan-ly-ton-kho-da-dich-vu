using System.Net.Http.Json;
using System.Text.Json;

namespace InventorySystem.Client.Api;

/// <summary>
/// Gọi Order API qua REST. Mọi lời gọi trả về <see cref="ApiResult{T}"/> thay vì ném ngoại lệ,
/// để giao diện tự quyết định cách hiển thị từng loại lỗi (400/404/409/503, mất kết nối, hết thời gian chờ).
/// </summary>
public sealed class OrderApiClient : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient http;

    public OrderApiClient(Uri baseAddress, TimeSpan timeout)
    {
        BaseAddress = baseAddress;
        Timeout = timeout;
        http = new HttpClient { BaseAddress = baseAddress, Timeout = timeout };
    }

    public Uri BaseAddress { get; }

    public TimeSpan Timeout { get; }

    public Task<ApiResult<HealthDto>> GetHealthAsync(CancellationToken ct = default) =>
        SendAsync<HealthDto>(c => http.GetAsync("/health", c), ct);

    public Task<ApiResult<List<ProductDto>>> GetProductsAsync(CancellationToken ct = default) =>
        SendAsync<List<ProductDto>>(c => http.GetAsync("/products", c), ct);

    public Task<ApiResult<OrderDto>> CreateOrderAsync(CreateOrderRequest request, CancellationToken ct = default) =>
        SendAsync<OrderDto>(c => http.PostAsJsonAsync("/orders", request, Json, c), ct);

    public Task<ApiResult<OrderDto>> GetOrderAsync(Guid id, CancellationToken ct = default) =>
        SendAsync<OrderDto>(c => http.GetAsync($"/orders/{id}", c), ct);

    private async Task<ApiResult<T>> SendAsync<T>(Func<CancellationToken, Task<HttpResponseMessage>> send, CancellationToken ct)
        where T : class
    {
        HttpResponseMessage response;
        try
        {
            response = await send(ct);
        }
        catch (HttpRequestException ex)
        {
            return ApiResult<T>.NoResponse($"Không kết nối được Order API ({BaseAddress}): {ex.Message}");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return ApiResult<T>.NoResponse($"Order API không phản hồi sau {Timeout.TotalSeconds:0} giây (hết thời gian chờ).");
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            T? value = null;
            ProblemDto? problem = null;

            if (!string.IsNullOrWhiteSpace(body))
            {
                try
                {
                    // Lỗi chuẩn (Results.Problem / ValidationProblem) có Content-Type application/problem+json;
                    // các phản hồi còn lại (kể cả 409/503 khi tạo đơn) chứa dữ liệu đơn hàng.
                    if (response.Content.Headers.ContentType?.MediaType == "application/problem+json")
                    {
                        problem = JsonSerializer.Deserialize<ProblemDto>(body, Json);
                    }
                    else
                    {
                        value = JsonSerializer.Deserialize<T>(body, Json);
                    }
                }
                catch (JsonException)
                {
                    // Nội dung không đúng định dạng mong đợi: giữ nguyên Body để hiển thị.
                }
            }

            return new ApiResult<T>((int)response.StatusCode, value, problem, body, null);
        }
    }

    public void Dispose() => http.Dispose();
}
