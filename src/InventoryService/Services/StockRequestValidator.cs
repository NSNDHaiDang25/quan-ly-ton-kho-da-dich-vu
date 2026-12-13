using Grpc.Core;
using InventorySystem.Contracts.Inventory;

namespace InventorySystem.InventoryService.Services;

/// <summary>
/// Kiểm tra và chuẩn hoá danh sách dòng hàng gửi tới Inventory Service.
/// Dùng chung cho CheckStock và ReserveStock.
/// </summary>
public static class StockRequestValidator
{
    /// <summary>
    /// Kiểm tra dữ liệu đầu vào và gộp các dòng trùng sản phẩm (cộng dồn số lượng).
    /// Ném RpcException InvalidArgument nếu dữ liệu không hợp lệ.
    /// </summary>
    public static Dictionary<string, int> MergeLines(IEnumerable<OrderLine> items)
    {
        var merged = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var line in items)
        {
            if (string.IsNullOrWhiteSpace(line.ProductId))
            {
                throw Invalid("product_id không được để trống.");
            }

            if (line.Quantity <= 0)
            {
                throw Invalid($"Số lượng của sản phẩm {line.ProductId} phải lớn hơn 0.");
            }

            var productId = line.ProductId.Trim();

            // Cộng bằng long rồi kiểm tra: tổng vượt int (nhiều dòng trùng sản phẩm với số lượng lớn) là lỗi dữ liệu
            // của client, trả InvalidArgument thay vì để OverflowException lọt ra thành mã Unknown.
            var total = (long)merged.GetValueOrDefault(productId) + line.Quantity;
            if (total > int.MaxValue)
            {
                throw Invalid($"Tổng số lượng của sản phẩm {productId} vượt quá giới hạn cho phép.");
            }

            merged[productId] = (int)total;
        }

        if (merged.Count == 0)
        {
            throw Invalid("Danh sách dòng hàng (items) không được rỗng.");
        }

        return merged;
    }

    /// <summary>
    /// Kiểm tra order_id gửi kèm ReserveStock/ReleaseStock (khoá dùng để giữ và hoàn trả hàng theo đơn).
    /// </summary>
    public static string RequireOrderId(string? orderId)
    {
        if (string.IsNullOrWhiteSpace(orderId))
        {
            throw Invalid("order_id không được để trống.");
        }

        var trimmed = orderId.Trim();
        if (trimmed.Length > 64)
        {
            throw Invalid("order_id dài tối đa 64 ký tự.");
        }

        return trimmed;
    }

    private static RpcException Invalid(string message)
        => new(new Status(StatusCode.InvalidArgument, message));
}
