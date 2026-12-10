namespace InventorySystem.Client.Api;

// Các kiểu dữ liệu JSON trao đổi với Order API (khớp với OrderEndpoints phía Order Service).

/// <summary>Sản phẩm và tồn kho (GET /products).</summary>
public sealed record ProductDto(string Id, string Sku, string Name, int AvailableQuantity, int ReservedQuantity);

/// <summary>Một dòng hàng của đơn.</summary>
public sealed record OrderItemDto(string ProductId, int Quantity);

/// <summary>Đơn hàng (POST /orders, GET /orders/{id}).</summary>
public sealed record OrderDto(
    Guid Id,
    string CustomerName,
    string Status,
    string? Reason,
    string? ReservationId,
    int ProcessingAttempts,
    DateTimeOffset? NextRetryAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<OrderItemDto> Items);

/// <summary>Dòng hàng trong yêu cầu tạo đơn.</summary>
public sealed record CreateOrderLine(string ProductId, int Quantity);

/// <summary>Nội dung yêu cầu POST /orders.</summary>
public sealed record CreateOrderRequest(string CustomerName, IReadOnlyList<CreateOrderLine> Items);

/// <summary>Kết quả GET /health của Order Service.</summary>
public sealed record HealthDto(string Service, string Status, string Database, DateTimeOffset Time);

/// <summary>
/// Thông tin lỗi chuẩn RFC 9457 (application/problem+json) mà Order API trả về,
/// <c>Errors</c> có giá trị khi dữ liệu đầu vào sai (400).
/// </summary>
public sealed record ProblemDto(string? Title, int? Status, string? Detail, Dictionary<string, string[]>? Errors);
