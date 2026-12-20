using Grpc.Core;
using InventorySystem.Contracts.Inventory;
using InventorySystem.OrderService.Data;
using InventorySystem.OrderService.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace InventorySystem.OrderService.Services;

/// <summary>
/// Luồng xử lý một đơn hàng:
/// 1. Lưu đơn vào Order DB với trạng thái Pending.
/// 2. Gọi Inventory.ReserveStock qua gRPC (có deadline và retry, xem InventoryClient).
/// 3. Cập nhật trạng thái: Confirmed (giữ được hàng), Rejected (thiếu hàng), Failed (Inventory không phản hồi).
/// Đơn Failed được OrderRecoveryWorker thử lại sau (ReserveStock idempotent theo order_id nên gọi lại an toàn);
/// hết số lần thử thì gọi ReleaseStock hoàn trả phần hàng có thể đã giữ rồi dừng.
/// Khi đã giữ hàng mà chắc chắn đơn chưa được lưu Confirmed, cũng gọi ReleaseStock để hoàn trả (bù trừ).
/// </summary>
public sealed class OrderProcessor(
    OrderDbContext db,
    InventoryClient inventory,
    IOptions<OrderProcessingOptions> options,
    TimeProvider time,
    ILogger<OrderProcessor> logger)
{
    /// <summary>Độ dài tối đa của lý do trạng thái, khớp cột StatusReason (varchar(1000)) trong Order DB.</summary>
    public const int MaxReasonLength = 1000;

    /// <summary>Số sản phẩm thiếu liệt kê tối đa trong lý do từ chối; phần còn lại ghi "và N sản phẩm khác".</summary>
    private const int MaxShortagesInReason = 10;

    private OrderProcessingOptions Options => options.Value;

    public sealed record NewOrderLine(string ProductId, int Quantity);

    public async Task<Order> CreateAsync(string customerName, IEnumerable<NewOrderLine> lines, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var order = new Order
        {
            Id = Guid.CreateVersion7(),
            CustomerName = customerName.Trim(),
            Status = OrderStatus.Pending,
            CreatedAt = now,
            UpdatedAt = now,
            // Gộp các dòng trùng sản phẩm để mỗi sản phẩm chỉ có một dòng trong đơn.
            Items = lines
                .GroupBy(l => l.ProductId.Trim(), StringComparer.Ordinal)
                .Select(g => new OrderItem
                {
                    Id = Guid.CreateVersion7(),
                    ProductId = g.Key,
                    Quantity = g.Sum(l => l.Quantity),
                })
                .ToList(),
        };

        // Mọi log trong luồng xử lý đơn (kể cả log của InventoryClient) đều kèm OrderId.
        using var scope = BeginOrderScope(logger, order.Id);

        db.Orders.Add(order);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Đã lưu đơn {OrderId} (Pending), {LineCount} dòng hàng", order.Id, order.Items.Count);

        try
        {
            await ProcessAsync(order);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Worker đã coi đơn Pending này là bỏ dở (request chờ Inventory lâu hơn OrderProcessing:StalePendingSeconds)
            // và lưu kết quả trước. Request bỏ kết quả của mình (không hoàn trả hàng, xem ProcessAsync), đọc lại trạng thái
            // worker đã lưu để trả mã HTTP theo trạng thái đó thay vì để lỗi xung đột thành 500.
            logger.LogInformation("Đơn {OrderId} vừa được luồng khác cập nhật, trả về trạng thái đã lưu", order.Id);
            await db.Entry(order).ReloadAsync(CancellationToken.None);
        }

        return order;
    }

    /// <summary>
    /// Xử lý (hoặc xử lý lại) một đơn Pending/Failed: gọi ReserveStock nếu còn lượt thử, ngược lại hoàn trả hàng và dừng.
    /// Không dùng CancellationToken của request HTTP để đơn vẫn được cập nhật kể cả khi client ngắt kết nối giữa chừng.
    /// </summary>
    public async Task ProcessAsync(Order order)
    {
        if (order.ProcessingAttempts >= Options.MaxAttempts)
        {
            await GiveUpAsync(order);
        }
        else
        {
            await ReserveAsync(order);
        }

        try
        {
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex) when (order.Status == OrderStatus.Confirmed && ex is not DbUpdateConcurrencyException)
        {
            // Đã giữ hàng nhưng lưu trạng thái đơn báo lỗi (Order DB lỗi): hoàn trả hàng để tồn kho không bị giữ "treo".
            // Không hoàn trả khi gặp DbUpdateConcurrencyException: luồng khác (request hoặc worker) đã lưu đơn trước,
            // và vì ReserveStock idempotent nên luồng đó rất có thể đã lưu Confirmed với cùng lần giữ hàng này.
            // Kết nối có thể đứt sau khi PostgreSQL đã COMMIT, nên phải đọc lại trạng thái thật trước khi hoàn trả:
            // hoàn trả hàng của một đơn đã lưu Confirmed sẽ làm bán quá số hàng có.
            switch (await ReadSavedStatusAsync(order.Id))
            {
                case OrderStatus.Confirmed:
                    logger.LogWarning(ex, "Lưu đơn {OrderId} báo lỗi nhưng Order DB đã ghi Confirmed, giữ nguyên hàng", order.Id);
                    break;

                case null:
                    // Không đọc được Order DB: chưa biết đơn đã lưu hay chưa nên không hoàn trả. Nếu đơn chưa lưu,
                    // worker xử lý lại sau và nhận kết quả giữ hàng cũ (ReserveStock idempotent).
                    logger.LogError(ex, "Không lưu được đơn {OrderId} và không đọc lại được trạng thái, chờ worker xử lý lại", order.Id);
                    throw;

                default:
                    logger.LogError(ex, "Không lưu được đơn {OrderId} sau khi đã giữ hàng, hoàn trả hàng", order.Id);
                    await TryReleaseAsync(order.Id);
                    throw;
            }
        }

        // Hai message template riêng để mỗi tham số là một giá trị có nghĩa. NextRetryAt đổi sẵn sang ISO 8601:
        // formatter JSON bỏ qua định dạng trong template và ghi DateTimeOffset theo dạng MM/dd/yyyy.
        if (order.NextRetryAt is { } nextRetryAt)
        {
            logger.LogInformation("Đơn {OrderId} chuyển sang {Status} (lần thử {Attempt}/{MaxAttempts}), thử lại lúc {NextRetryAt}",
                order.Id, order.Status, order.ProcessingAttempts, Options.MaxAttempts, nextRetryAt.ToString("O"));
        }
        else
        {
            logger.LogInformation("Đơn {OrderId} chuyển sang {Status} (lần thử {Attempt}/{MaxAttempts})",
                order.Id, order.Status, order.ProcessingAttempts, Options.MaxAttempts);
        }
    }

    private async Task ReserveAsync(Order order)
    {
        order.ProcessingAttempts++;

        try
        {
            var reply = await inventory.ReserveStockAsync(
                order.Id, order.Items.Select(i => (i.ProductId, i.Quantity)), CancellationToken.None);

            if (reply.Success)
            {
                SetFinalStatus(order, OrderStatus.Confirmed, reason: null);
                order.ReservationId = reply.ReservationId;
            }
            else
            {
                SetFinalStatus(order, OrderStatus.Rejected, DescribeShortages(reply));
            }
        }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.InvalidArgument)
        {
            // Inventory từ chối dữ liệu đơn: lỗi nghiệp vụ, gọi lại cũng không khác.
            SetFinalStatus(order, OrderStatus.Rejected, ex.Status.Detail);
        }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.FailedPrecondition)
        {
            // Hàng giữ cho đơn đã được hoàn trả trước đó (bù trừ sau khi lưu đơn lỗi): không phải thiếu hàng,
            // nên đơn dừng ở Failed (không thử lại) thay vì Rejected.
            SetFinalStatus(order, OrderStatus.Failed,
                $"Không xử lý được đơn: {ex.Status.Detail} Vui lòng đặt lại đơn.");
        }
        catch (RpcException ex)
        {
            // Các mã còn lại coi là lỗi tạm thời: Unavailable/DeadlineExceeded/Aborted (Inventory dừng, quá tải,
            // mạng chập chờn) và Unknown/Internal/ResourceExhausted... (Inventory gặp sự cố, ví dụ mất kết nối Inventory DB).
            // Với DeadlineExceeded, Inventory có thể đã giữ hàng nhưng phản hồi không về kịp: lần thử lại sẽ nhận
            // kết quả cũ nhờ ReserveStock idempotent. Số lần thử có giới hạn nên lỗi không tự hết cũng sẽ dừng.
            logger.LogWarning("Không giữ được hàng cho đơn {OrderId} (lần {Attempt}/{MaxAttempts}): {StatusCode} {Detail}",
                order.Id, order.ProcessingAttempts, Options.MaxAttempts, ex.StatusCode, ex.Status.Detail);

            if (order.ProcessingAttempts < Options.MaxAttempts)
            {
                var delay = RetryDelay(order.ProcessingAttempts);
                order.Status = OrderStatus.Failed;
                order.StatusReason = $"Inventory Service tạm thời không khả dụng ({ex.StatusCode}). " +
                    $"Hệ thống sẽ tự thử lại sau {delay.TotalSeconds:0} giây (đã thử {order.ProcessingAttempts}/{Options.MaxAttempts} lần).";
                order.NextRetryAt = time.GetUtcNow().Add(delay);
                order.UpdatedAt = time.GetUtcNow();
            }
            else
            {
                await GiveUpAsync(order);
            }
        }
    }

    /// <summary>
    /// Hết số lần thử: đơn dừng ở Failed. Gọi ReleaseStock để chắc chắn không còn hàng bị giữ cho đơn
    /// (trường hợp một lần gọi trước đã giữ được hàng nhưng bị timeout). Nếu chưa hoàn trả được, worker sẽ thử lại sau.
    /// </summary>
    private async Task GiveUpAsync(Order order)
    {
        var released = await TryReleaseAsync(order.Id);

        order.Status = OrderStatus.Failed;
        order.UpdatedAt = time.GetUtcNow();
        order.StatusReason = $"Không giữ được hàng sau {order.ProcessingAttempts} lần thử do Inventory Service không khả dụng. Vui lòng đặt lại đơn."
            + (released ? "" : " (Đang chờ hoàn trả hàng đã giữ.)");
        order.NextRetryAt = released ? null : time.GetUtcNow().Add(TimeSpan.FromSeconds(Options.MaxRetryDelaySeconds));

        if (released)
        {
            logger.LogWarning("Đơn {OrderId} dừng ở Failed sau {Attempts} lần thử", order.Id, order.ProcessingAttempts);
        }
    }

    /// <summary>
    /// Hoàn trả hàng đã giữ cho đơn (bù trừ khi xử lý lỗi). Lỗi khi hoàn trả chỉ ghi log, không ném ra ngoài.
    /// </summary>
    private async Task<bool> TryReleaseAsync(Guid orderId)
    {
        try
        {
            await inventory.ReleaseStockAsync(orderId, CancellationToken.None);
            return true;
        }
        catch (RpcException ex)
        {
            logger.LogError(ex, "Không hoàn trả được hàng cho đơn {OrderId}", orderId);
            return false;
        }
    }

    /// <summary>Đọc trạng thái đơn đang có trong Order DB; null nếu không đọc được.</summary>
    private async Task<OrderStatus?> ReadSavedStatusAsync(Guid orderId)
    {
        try
        {
            return await db.Orders
                .AsNoTracking()
                .Where(o => o.Id == orderId)
                .Select(o => (OrderStatus?)o.Status)
                .FirstOrDefaultAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Không đọc lại được trạng thái đơn {OrderId} từ Order DB", orderId);
            return null;
        }
    }

    /// <summary>
    /// Mở logging scope gắn OrderId cho các log ghi trong phạm vi using. Dùng message template (không dùng Dictionary)
    /// để console log dạng simple in ra "OrderId:..." thay vì tên kiểu Dictionary.
    /// </summary>
    public static IDisposable? BeginOrderScope(ILogger logger, Guid orderId)
        => logger.BeginScope("OrderId:{OrderId}", orderId);

    private TimeSpan RetryDelay(int attempts)
        => TimeSpan.FromSeconds(Math.Min(Options.RetryDelaySeconds * attempts, Options.MaxRetryDelaySeconds));

    private void SetFinalStatus(Order order, OrderStatus status, string? reason)
    {
        order.Status = status;
        order.StatusReason = LimitReason(reason);
        order.NextRetryAt = null;
        order.UpdatedAt = time.GetUtcNow();
    }

    private static string DescribeShortages(ReserveStockReply reply)
    {
        if (reply.Shortages.Count == 0)
        {
            return string.IsNullOrWhiteSpace(reply.Message) ? "Không đủ hàng." : reply.Message;
        }

        var details = reply.Shortages
            .Take(MaxShortagesInReason)
            .Select(s => $"{s.ProductId} (đặt {s.Requested}, còn {s.Available})");
        var more = reply.Shortages.Count - MaxShortagesInReason;
        return "Không đủ hàng: " + string.Join(", ", details) + (more > 0 ? $" và {more} sản phẩm khác" : "");
    }

    /// <summary>
    /// Cắt lý do trạng thái cho vừa cột StatusReason; chuỗi dài hơn làm PostgreSQL báo lỗi khi lưu đơn
    /// (đơn kẹt ở Pending). Lý do từ Inventory (Message, Status.Detail) không bị giới hạn độ dài.
    /// </summary>
    public static string? LimitReason(string? reason)
        => reason is null || reason.Length <= MaxReasonLength ? reason : reason[..(MaxReasonLength - 3)] + "...";
}
