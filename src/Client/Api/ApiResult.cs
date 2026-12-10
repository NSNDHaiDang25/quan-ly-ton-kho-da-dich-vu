namespace InventorySystem.Client.Api;

/// <summary>
/// Kết quả một lần gọi Order API.
/// - Có phản hồi: <see cref="StatusCode"/> là mã HTTP; <see cref="Value"/> là dữ liệu đọc được (kể cả khi mã lỗi,
///   ví dụ đơn Rejected trả 409 kèm đơn hàng); <see cref="Problem"/> là thông tin lỗi dạng problem+json.
/// - Không có phản hồi (không kết nối được, hết thời gian chờ): <see cref="StatusCode"/> = null và
///   <see cref="TransportError"/> mô tả lỗi.
/// </summary>
public sealed record ApiResult<T>(int? StatusCode, T? Value, ProblemDto? Problem, string Body, string? TransportError)
    where T : class
{
    public bool HasResponse => StatusCode is not null;

    public bool IsSuccess => StatusCode is >= 200 and < 300 && Value is not null;

    public static ApiResult<T> NoResponse(string error) => new(null, null, null, "", error);
}
