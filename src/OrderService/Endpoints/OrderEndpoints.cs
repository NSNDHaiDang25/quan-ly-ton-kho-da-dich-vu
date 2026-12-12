using Grpc.Core;
using InventorySystem.OrderService.Data;
using InventorySystem.OrderService.Data.Entities;
using InventorySystem.OrderService.Services;
using Microsoft.EntityFrameworkCore;

namespace InventorySystem.OrderService.Endpoints;

/// <summary>
/// Order API - các REST endpoint phía client (ASP.NET Core Minimal API).
/// </summary>
public static class OrderEndpoints
{
    private const int MaxLinesPerOrder = 50;
    private const int MaxQuantityPerLine = 10_000;

    public sealed record ProductDto(string Id, string Sku, string Name, int AvailableQuantity, int ReservedQuantity);

    public sealed record CreateOrderLine(string? ProductId, int Quantity);

    public sealed record CreateOrderRequest(string? CustomerName, List<CreateOrderLine>? Items);

    public sealed record OrderItemDto(string ProductId, int Quantity);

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

    public static IEndpointRouteBuilder MapOrderEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/products", GetProducts).WithName("GetProducts");
        app.MapPost("/orders", CreateOrder).WithName("CreateOrder");
        app.MapGet("/orders/{id:guid}", GetOrderById).WithName("GetOrderById");
        return app;
    }

    private static async Task<IResult> GetProducts(InventoryClient inventory, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        var logger = loggerFactory.CreateLogger("OrderApi.Products");
        try
        {
            var products = await inventory.GetProductsAsync(ct);
            return Results.Ok(products.Select(p => new ProductDto(p.Id, p.Sku, p.Name, p.AvailableQuantity, p.ReservedQuantity)));
        }
        catch (RpcException ex) when (ex.StatusCode is not StatusCode.Cancelled)
        {
            // Unavailable/DeadlineExceeded (Inventory dừng, quá tải) và Unknown/Internal (Inventory gặp sự cố,
            // ví dụ mất kết nối Inventory DB) đều là lỗi phía Inventory: trả 503 thay vì để lọt ra 500.
            logger.LogError(ex, "Không lấy được danh sách sản phẩm từ Inventory Service ({StatusCode})", ex.StatusCode);
            return Results.Problem("Inventory Service tạm thời không khả dụng.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    /// <summary>
    /// Tạo đơn hàng. Mã trả về theo trạng thái cuối của đơn:
    /// 201 Confirmed, 409 Rejected (không đủ hàng), 503 Failed (Inventory không khả dụng, hệ thống sẽ tự thử lại).
    /// Trong mọi trường hợp đơn đều đã được lưu và tra cứu được qua GET /orders/{id}.
    /// </summary>
    private static async Task<IResult> CreateOrder(CreateOrderRequest? request, OrderProcessor processor, CancellationToken ct)
    {
        var errors = Validate(request);
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var order = await processor.CreateAsync(
            request!.CustomerName!,
            request.Items!.Select(i => new OrderProcessor.NewOrderLine(i.ProductId!, i.Quantity)),
            ct);

        var dto = ToDto(order);
        return order.Status switch
        {
            OrderStatus.Confirmed => Results.Created($"/orders/{order.Id}", dto),
            OrderStatus.Rejected => Results.Conflict(dto),
            _ => Results.Json(dto, statusCode: StatusCodes.Status503ServiceUnavailable),
        };
    }

    private static async Task<IResult> GetOrderById(Guid id, OrderDbContext db, CancellationToken ct)
    {
        var order = await db.Orders
            .AsNoTracking()
            .Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.Id == id, ct);

        return order is null
            ? Results.Problem($"Không tìm thấy đơn hàng {id}.", statusCode: StatusCodes.Status404NotFound)
            : Results.Ok(ToDto(order));
    }

    private static Dictionary<string, string[]> Validate(CreateOrderRequest? request)
    {
        var errors = new Dictionary<string, string[]>();

        if (request is null)
        {
            errors["body"] = ["Thiếu nội dung yêu cầu."];
            return errors;
        }

        if (string.IsNullOrWhiteSpace(request.CustomerName))
        {
            errors["customerName"] = ["Tên khách hàng không được để trống."];
        }
        else if (request.CustomerName.Trim().Length > 200)
        {
            errors["customerName"] = ["Tên khách hàng dài tối đa 200 ký tự."];
        }

        if (request.Items is null || request.Items.Count == 0)
        {
            errors["items"] = ["Đơn hàng phải có ít nhất một dòng hàng."];
            return errors;
        }

        if (request.Items.Count > MaxLinesPerOrder)
        {
            errors["items"] = [$"Đơn hàng có tối đa {MaxLinesPerOrder} dòng hàng."];
        }

        for (var i = 0; i < request.Items.Count; i++)
        {
            var line = request.Items[i];
            if (line is null)
            {
                // JSON dạng "items": [null] - không có dòng hàng để kiểm tra tiếp.
                errors[$"items[{i}]"] = ["Dòng hàng không được để trống."];
                continue;
            }

            if (string.IsNullOrWhiteSpace(line.ProductId) || line.ProductId.Trim().Length > 32)
            {
                errors[$"items[{i}].productId"] = ["Mã sản phẩm không hợp lệ."];
            }

            if (line.Quantity is <= 0 or > MaxQuantityPerLine)
            {
                errors[$"items[{i}].quantity"] = [$"Số lượng phải từ 1 đến {MaxQuantityPerLine}."];
            }
        }

        return errors;
    }

    private static OrderDto ToDto(Order order) => new(
        order.Id,
        order.CustomerName,
        order.Status.ToString(),
        order.StatusReason,
        order.ReservationId,
        order.ProcessingAttempts,
        order.NextRetryAt,
        order.CreatedAt,
        order.UpdatedAt,
        order.Items.Select(i => new OrderItemDto(i.ProductId, i.Quantity)).ToList());
}
