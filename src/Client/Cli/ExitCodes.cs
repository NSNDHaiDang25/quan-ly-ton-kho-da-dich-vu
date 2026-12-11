namespace InventorySystem.Client.Cli;

/// <summary>
/// Mã thoát của client ở chế độ dòng lệnh, để script (demo, CI) biết kết quả mà không cần đọc nội dung in ra.
/// </summary>
public static class ExitCodes
{
    /// <summary>Thành công: lấy được dữ liệu, đơn tạo ra đã Confirmed.</summary>
    public const int Success = 0;

    /// <summary>Lỗi khác không thuộc các nhóm dưới (HTTP 5xx khác 503, phản hồi không đọc được...).</summary>
    public const int Error = 1;

    /// <summary>Sai cú pháp lệnh hoặc tham số (thiếu tham số, sai định dạng dòng hàng, mã đơn không phải GUID...).</summary>
    public const int Usage = 2;

    /// <summary>Không kết nối được Order API hoặc hết thời gian chờ.</summary>
    public const int ConnectionFailed = 3;

    /// <summary>HTTP 400: Order API báo dữ liệu không hợp lệ, đơn không được tạo.</summary>
    public const int InvalidData = 4;

    /// <summary>HTTP 404: không tìm thấy đơn hàng.</summary>
    public const int NotFound = 5;

    /// <summary>HTTP 409: đơn bị từ chối vì không đủ hàng (đơn vẫn được lưu ở trạng thái Rejected).</summary>
    public const int Rejected = 6;

    /// <summary>HTTP 503: Inventory/Order DB tạm thời không khả dụng (khi tạo đơn: đơn được lưu ở trạng thái Failed và tự thử lại).</summary>
    public const int Unavailable = 7;

    /// <summary>Mã thoát tương ứng với mã HTTP của một phản hồi không thành công.</summary>
    public static int FromHttpStatus(int status) => status switch
    {
        >= 200 and < 300 => Success,
        400 => InvalidData,
        404 => NotFound,
        409 => Rejected,
        503 => Unavailable,
        _ => Error,
    };
}
