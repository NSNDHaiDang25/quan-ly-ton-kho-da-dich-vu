using Grpc.Core;
using InventorySystem.Contracts.Inventory;

namespace InventorySystem.InventoryService.Services;

/// <summary>
/// Kiểm tra và chuẩn hoá danh sách dòng hàng gửi tới Inventory Service.
/// Dùng chung cho CheckStock và (các tuần sau) ReserveStock.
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
            merged[productId] = checked(merged.GetValueOrDefault(productId) + line.Quantity);
        }

        if (merged.Count == 0)
        {
            throw Invalid("Danh sách dòng hàng (items) không được rỗng.");
        }

        return merged;
    }

    private static RpcException Invalid(string message)
        => new(new Status(StatusCode.InvalidArgument, message));
}
