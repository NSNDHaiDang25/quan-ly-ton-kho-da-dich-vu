namespace InventorySystem.OrderService.Services;

/// <summary>
/// Cấu hình kết nối tới Inventory Service (mục "Services" trong appsettings / biến môi trường Services__...).
/// </summary>
public sealed class InventoryClientOptions
{
    public const string SectionName = "Services";

    /// <summary>Địa chỉ gRPC của Inventory Service.</summary>
    public string InventoryGrpcUrl { get; set; } = "";

    /// <summary>Thời gian chờ tối đa (deadline) cho một lời gọi gRPC, tính cả các lần retry.</summary>
    public double InventoryTimeoutSeconds { get; set; } = 5;

    /// <summary>Số lần gọi tối đa (lần đầu + retry) khi Inventory trả về lỗi tạm thời.</summary>
    public int InventoryMaxAttempts { get; set; } = 4;
}
