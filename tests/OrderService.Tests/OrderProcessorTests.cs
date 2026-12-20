using Grpc.Core;
using InventorySystem.Contracts.Inventory;
using InventorySystem.OrderService.Data;
using InventorySystem.OrderService.Data.Entities;
using InventorySystem.OrderService.Services;
using InventorySystem.OrderService.Tests.Fakes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace InventorySystem.OrderService.Tests;

/// <summary>
/// Kiểm thử OrderProcessor với Inventory giả (FakeInventoryGrpcClient) và Order DB trong bộ nhớ (EF Core InMemory):
/// Confirmed / Rejected / Failed có hẹn thử lại / hết lượt thử, phân loại mã lỗi gRPC, rút gọn lý do,
/// bù trừ ReleaseStock khi lưu đơn lỗi.
/// </summary>
public sealed class OrderProcessorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 8, 0, 0, TimeSpan.Zero);

    private readonly FakeInventoryGrpcClient _inventory = new();
    private readonly FixedTimeProvider _time = new(Now);
    private readonly OrderProcessingOptions _options = new() { MaxAttempts = 5, RetryDelaySeconds = 10, MaxRetryDelaySeconds = 25 };

    // Mỗi test một CSDL riêng; các DbContext trong cùng test dùng chung tên nên thấy cùng dữ liệu.
    private readonly string _dbName = TestDatabase.NewName("order-processor");

    private OrderDbContext NewDb(params IInterceptor[] interceptors)
    {
        var options = new DbContextOptionsBuilder<OrderDbContext>();
        options.UseTestDatabase(_dbName).AddInterceptors(interceptors);
        return new OrderDbContext(options.Options);
    }

    private OrderProcessor NewProcessor(OrderDbContext db)
        => new(
            db,
            new InventoryClient(_inventory, Options.Create(new InventoryClientOptions()), NullLogger<InventoryClient>.Instance),
            Options.Create(_options),
            _time,
            NullLogger<OrderProcessor>.Instance);

    private static OrderProcessor.NewOrderLine Line(string productId, int quantity) => new(productId, quantity);

    private static Task<Order> CreateOrderAsync(OrderProcessor processor)
        => processor.CreateAsync("Khách test", [Line("P001", 2)], CancellationToken.None);

    private async Task<Order> LoadAsync(Guid id)
    {
        await using var db = NewDb();
        return await db.Orders.Include(o => o.Items).SingleAsync(o => o.Id == id);
    }

    [Fact]
    public async Task CreateAsync_GiuDuocHang_Confirmed_GopDongTrungVaLuuVaoDb()
    {
        await using var db = NewDb();

        var order = await NewProcessor(db).CreateAsync(
            "  Nguyễn Văn A ", [Line("P001", 2), Line(" P001", 3), Line("P002", 1)], CancellationToken.None);

        Assert.Equal(OrderStatus.Confirmed, order.Status);
        Assert.Equal(FakeInventoryGrpcClient.DefaultReservationId, order.ReservationId);
        Assert.Equal(1, order.ProcessingAttempts);
        Assert.Null(order.StatusReason);
        Assert.Null(order.NextRetryAt);
        Assert.Equal("Nguyễn Văn A", order.CustomerName);

        // Gửi sang Inventory một dòng cho mỗi sản phẩm, order_id là khoá idempotent.
        var request = Assert.Single(_inventory.ReserveCalls);
        Assert.Equal(order.Id.ToString(), request.OrderId);
        Assert.Equal(2, request.Items.Count);
        Assert.Equal(5, request.Items.Single(i => i.ProductId == "P001").Quantity);
        Assert.Empty(_inventory.ReleaseCalls);

        var saved = await LoadAsync(order.Id);
        Assert.Equal(OrderStatus.Confirmed, saved.Status);
        Assert.Equal(2, saved.Items.Count);
        Assert.Equal(5, saved.Items.Single(i => i.ProductId == "P001").Quantity);
    }

    [Fact]
    public async Task CreateAsync_ThieuHang_Rejected_LyDoLietKeSanPhamThieu()
    {
        _inventory.OnReserve = _ => new ReserveStockReply
        {
            Success = false,
            Shortages = { new StockShortage { ProductId = "P001", Requested = 5, Available = 2 } },
        };
        await using var db = NewDb();

        var order = await CreateOrderAsync(NewProcessor(db));

        Assert.Equal(OrderStatus.Rejected, order.Status);
        Assert.Equal("Không đủ hàng: P001 (đặt 5, còn 2)", order.StatusReason);
        Assert.Null(order.ReservationId);
        Assert.Null(order.NextRetryAt);
        Assert.Equal(OrderStatus.Rejected, (await LoadAsync(order.Id)).Status);
    }

    [Fact]
    public async Task CreateAsync_ThieuNhieuSanPham_ChiLietKe10VaGhiSoConLai()
    {
        _inventory.OnReserve = _ =>
        {
            var reply = new ReserveStockReply { Success = false };
            reply.Shortages.AddRange(Enumerable.Range(1, 15)
                .Select(i => new StockShortage { ProductId = $"P{i:000}", Requested = 2, Available = 1 }));
            return reply;
        };
        await using var db = NewDb();

        var order = await CreateOrderAsync(NewProcessor(db));

        Assert.Equal(OrderStatus.Rejected, order.Status);
        Assert.Contains("P010 (đặt 2, còn 1)", order.StatusReason);
        Assert.DoesNotContain("P011", order.StatusReason);
        Assert.EndsWith(" và 5 sản phẩm khác", order.StatusReason);
    }

    [Fact]
    public async Task CreateAsync_LyDoTuInventoryQuaDai_RutGonVuaCotStatusReason()
    {
        _inventory.OnReserve = _ => new ReserveStockReply { Success = false, Message = new string('x', 5000) };
        await using var db = NewDb();

        var order = await CreateOrderAsync(NewProcessor(db));

        Assert.Equal(OrderStatus.Rejected, order.Status);
        Assert.NotNull(order.StatusReason);
        Assert.Equal(OrderProcessor.MaxReasonLength, order.StatusReason.Length);
        Assert.EndsWith("...", order.StatusReason);
    }

    [Fact]
    public async Task CreateAsync_InventoryTuChoiDuLieu_InvalidArgument_Rejected()
    {
        _inventory.OnReserve = _ => throw FakeInventoryGrpcClient.Error(StatusCode.InvalidArgument, "Không tìm thấy sản phẩm P999.");
        await using var db = NewDb();

        var order = await CreateOrderAsync(NewProcessor(db));

        Assert.Equal(OrderStatus.Rejected, order.Status);
        Assert.Equal("Không tìm thấy sản phẩm P999.", order.StatusReason);
        Assert.Null(order.NextRetryAt);
    }

    [Theory]
    [InlineData(StatusCode.Unavailable)]
    [InlineData(StatusCode.DeadlineExceeded)]
    [InlineData(StatusCode.Aborted)]
    [InlineData(StatusCode.Unknown)]
    [InlineData(StatusCode.Internal)]
    public async Task CreateAsync_LoiTamThoi_FailedVaHenThuLai(StatusCode code)
    {
        // Unknown/Internal (ví dụ Inventory mất kết nối Inventory DB) cũng là lỗi tạm thời: đơn Failed và tự thử lại,
        // không để lọt ra ngoài thành HTTP 500.
        _inventory.OnReserve = _ => throw FakeInventoryGrpcClient.Error(code);
        await using var db = NewDb();

        var order = await CreateOrderAsync(NewProcessor(db));

        Assert.Equal(OrderStatus.Failed, order.Status);
        Assert.Equal(1, order.ProcessingAttempts);
        Assert.Equal(Now.AddSeconds(10), order.NextRetryAt);
        Assert.Contains(code.ToString(), order.StatusReason);
        Assert.Null(order.ReservationId);
        Assert.Empty(_inventory.ReleaseCalls);

        var saved = await LoadAsync(order.Id);
        Assert.Equal(OrderStatus.Failed, saved.Status);
        Assert.Equal(Now.AddSeconds(10), saved.NextRetryAt);
    }

    [Fact]
    public async Task CreateAsync_HangDaBiHoanTraTruocDo_FailedPrecondition_FailedKhongThuLai()
    {
        _inventory.OnReserve = _ => throw FakeInventoryGrpcClient.Error(StatusCode.FailedPrecondition, "Hàng của đơn đã được hoàn trả.");
        await using var db = NewDb();

        var order = await CreateOrderAsync(NewProcessor(db));

        // Không phải thiếu hàng nên không Rejected; cũng không thử lại vì gọi lại vẫn nhận cùng lỗi.
        Assert.Equal(OrderStatus.Failed, order.Status);
        Assert.Null(order.NextRetryAt);
        Assert.Contains("Hàng của đơn đã được hoàn trả.", order.StatusReason);
        Assert.Contains("Vui lòng đặt lại đơn", order.StatusReason);
    }

    [Fact]
    public async Task ProcessAsync_ThuLaiNhieuLan_GianCachTangDanVaKhongVuotToiDa()
    {
        _inventory.OnReserve = _ => throw FakeInventoryGrpcClient.Error(StatusCode.Unavailable);
        await using var db = NewDb();
        var processor = NewProcessor(db);

        var order = await CreateOrderAsync(processor);
        Assert.Equal(Now.AddSeconds(10), order.NextRetryAt);

        await processor.ProcessAsync(order);
        Assert.Equal(2, order.ProcessingAttempts);
        Assert.Equal(Now.AddSeconds(20), order.NextRetryAt);

        await processor.ProcessAsync(order);
        Assert.Equal(3, order.ProcessingAttempts);
        Assert.Equal(Now.AddSeconds(25), order.NextRetryAt); // 30 giây bị chặn bởi MaxRetryDelaySeconds = 25
    }

    [Fact]
    public async Task ProcessAsync_InventoryHoatDongLai_FailedThanhConfirmed()
    {
        _inventory.OnReserve = _ => throw FakeInventoryGrpcClient.Error(StatusCode.Unavailable);
        await using var db = NewDb();
        var processor = NewProcessor(db);
        var order = await CreateOrderAsync(processor);

        _inventory.OnReserve = _ => new ReserveStockReply { Success = true, ReservationId = "RES-2" };
        await processor.ProcessAsync(order);

        Assert.Equal(OrderStatus.Confirmed, order.Status);
        Assert.Equal("RES-2", order.ReservationId);
        Assert.Equal(2, order.ProcessingAttempts);
        Assert.Null(order.NextRetryAt);
        Assert.Null(order.StatusReason);
        // Cả hai lần gọi dùng cùng order_id nên Inventory không giữ hàng hai lần.
        Assert.All(_inventory.ReserveCalls, r => Assert.Equal(order.Id.ToString(), r.OrderId));
        Assert.Equal(OrderStatus.Confirmed, (await LoadAsync(order.Id)).Status);
    }

    [Fact]
    public async Task ProcessAsync_HetLuotThu_HoanTraHangVaDungOFailed()
    {
        _options.MaxAttempts = 2;
        _inventory.OnReserve = _ => throw FakeInventoryGrpcClient.Error(StatusCode.Unavailable);
        await using var db = NewDb();
        var processor = NewProcessor(db);
        var order = await CreateOrderAsync(processor);

        await processor.ProcessAsync(order);

        Assert.Equal(OrderStatus.Failed, order.Status);
        Assert.Equal(2, order.ProcessingAttempts);
        Assert.Null(order.NextRetryAt);
        Assert.Contains("sau 2 lần thử", order.StatusReason);
        Assert.DoesNotContain("Đang chờ hoàn trả", order.StatusReason);
        var release = Assert.Single(_inventory.ReleaseCalls);
        Assert.Equal(order.Id.ToString(), release.OrderId);

        var saved = await LoadAsync(order.Id);
        Assert.Equal(OrderStatus.Failed, saved.Status);
        Assert.Null(saved.NextRetryAt);
    }

    [Fact]
    public async Task ProcessAsync_HetLuotThuNhungChuaHoanTraDuoc_HenLaiChiDeHoanTra()
    {
        _options.MaxAttempts = 2;
        _inventory.OnReserve = _ => throw FakeInventoryGrpcClient.Error(StatusCode.Unavailable);
        _inventory.OnRelease = _ => throw FakeInventoryGrpcClient.Error(StatusCode.Unavailable);
        await using var db = NewDb();
        var processor = NewProcessor(db);
        var order = await CreateOrderAsync(processor);

        await processor.ProcessAsync(order);

        Assert.Equal(OrderStatus.Failed, order.Status);
        Assert.Equal(Now.AddSeconds(_options.MaxRetryDelaySeconds), order.NextRetryAt);
        Assert.Contains("Đang chờ hoàn trả", order.StatusReason);

        // Lần worker xử lý sau: không gọi ReserveStock nữa (đã hết lượt), chỉ hoàn trả hàng rồi dừng hẳn.
        _inventory.OnRelease = _ => new ReleaseStockReply { Success = true };
        await processor.ProcessAsync(order);

        Assert.Equal(2, _inventory.ReserveCalls.Count);
        Assert.Equal(2, _inventory.ReleaseCalls.Count);
        Assert.Equal(2, order.ProcessingAttempts);
        Assert.Equal(OrderStatus.Failed, order.Status);
        Assert.Null(order.NextRetryAt);
        Assert.DoesNotContain("Đang chờ hoàn trả", order.StatusReason);
    }

    [Fact]
    public async Task CreateAsync_DaGiuHangNhungLuuDonLoi_HoanTraHangVaNemLoi()
    {
        // Lần SaveChanges thứ nhất lưu đơn Pending, lần thứ hai (lưu Confirmed) lỗi.
        await using var db = NewDb(new FailingSaveChangesInterceptor(2, () => new DbUpdateException("Order DB lỗi giả lập")));

        await Assert.ThrowsAsync<DbUpdateException>(() => CreateOrderAsync(NewProcessor(db)));

        var release = Assert.Single(_inventory.ReleaseCalls);
        var reserve = Assert.Single(_inventory.ReserveCalls);
        Assert.Equal(reserve.OrderId, release.OrderId);
    }

    [Fact]
    public async Task CreateAsync_LuuConfirmedBaoLoiNhungDaCommit_KhongHoanTraHang()
    {
        // Order DB đã ghi Confirmed rồi kết nối mới đứt: hoàn trả hàng lúc này sẽ làm đơn Confirmed không còn hàng giữ.
        await using var db = NewDb(new FailingAfterSaveInterceptor(2, () => new DbUpdateException("Mất kết nối giả lập")));

        var order = await CreateOrderAsync(NewProcessor(db));

        Assert.Equal(OrderStatus.Confirmed, order.Status);
        Assert.Equal(OrderStatus.Confirmed, (await LoadAsync(order.Id)).Status);
        Assert.Empty(_inventory.ReleaseCalls);
    }

    [Fact]
    public async Task CreateAsync_LuuDonLoiVaKhongDocLaiDuoc_KhongHoanTra_ThuLaiThanhConfirmed()
    {
        // Đóng DbContext ngay lúc lưu để câu đọc lại trạng thái cũng lỗi, giống khi Order DB dừng hẳn.
        OrderDbContext? db = null;
        db = NewDb(new FailingSaveChangesInterceptor(2, () =>
        {
            db!.Dispose();
            return new DbUpdateException("Order DB dừng giả lập");
        }));

        await Assert.ThrowsAnyAsync<Exception>(() => CreateOrderAsync(NewProcessor(db)));

        Assert.Empty(_inventory.ReleaseCalls);
        var orderId = Guid.Parse(Assert.Single(_inventory.ReserveCalls).OrderId);
        Assert.Equal(OrderStatus.Pending, (await LoadAsync(orderId)).Status);

        // Order DB hoạt động lại: worker xử lý đơn Pending bị bỏ dở, gọi ReserveStock với cùng order_id.
        await using var retryDb = NewDb();
        var order = await retryDb.Orders.Include(o => o.Items).SingleAsync(o => o.Id == orderId);
        await NewProcessor(retryDb).ProcessAsync(order);

        Assert.Equal(OrderStatus.Confirmed, (await LoadAsync(orderId)).Status);
        Assert.Empty(_inventory.ReleaseCalls);
    }

    [Fact]
    public async Task CreateAsync_XungDotCapNhatDon_KhongHoanTraHang_TraVeTrangThaiDaLuu()
    {
        // Request gặp Inventory lỗi (Failed) trong lúc worker coi đơn Pending là bỏ dở và lưu Confirmed trước.
        // Request lưu sau gặp xung đột: không hoàn trả lần giữ hàng worker đã ghi nhận, không ném lỗi (thành 500)
        // mà trả về đúng trạng thái worker đã lưu.
        _inventory.OnReserve = _ => throw FakeInventoryGrpcClient.Error(StatusCode.Unavailable);
        await using var db = NewDb(new FailingSaveChangesInterceptor(2, () =>
        {
            using var workerDb = NewDb();
            var saved = workerDb.Orders.Single();
            saved.Status = OrderStatus.Confirmed;
            saved.ReservationId = "RES-WORKER";
            saved.ProcessingAttempts = 1;
            workerDb.SaveChanges();
            return new DbUpdateConcurrencyException("Xung đột giả lập");
        }));

        var order = await CreateOrderAsync(NewProcessor(db));

        Assert.Equal(OrderStatus.Confirmed, order.Status);
        Assert.Equal("RES-WORKER", order.ReservationId);
        Assert.Null(order.NextRetryAt);
        Assert.Single(_inventory.ReserveCalls);
        Assert.Empty(_inventory.ReleaseCalls);
        Assert.Equal(OrderStatus.Confirmed, (await LoadAsync(order.Id)).Status);
    }

    [Fact]
    public async Task CreateAsync_ThieuHangVaLuuDonLoi_KhongHoanTra()
    {
        _inventory.OnReserve = _ => new ReserveStockReply { Success = false, Message = "Không đủ hàng." };
        await using var db = NewDb(new FailingSaveChangesInterceptor(2, () => new DbUpdateException("Order DB lỗi giả lập")));

        await Assert.ThrowsAsync<DbUpdateException>(() => CreateOrderAsync(NewProcessor(db)));

        Assert.Empty(_inventory.ReleaseCalls);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(999)]
    [InlineData(1000)]
    public void LimitReason_KhongVuotGioiHan_GiuNguyen(int length)
    {
        var reason = new string('a', length);

        Assert.Equal(reason, OrderProcessor.LimitReason(reason));
    }

    [Theory]
    [InlineData(1001)]
    [InlineData(20_000)]
    public void LimitReason_VuotGioiHan_CatConDungMaxReasonLength(int length)
    {
        var limited = OrderProcessor.LimitReason(new string('a', length));

        Assert.NotNull(limited);
        Assert.Equal(OrderProcessor.MaxReasonLength, limited.Length);
        Assert.EndsWith("...", limited);
    }

    [Fact]
    public void LimitReason_Null_GiuNguyen()
    {
        Assert.Null(OrderProcessor.LimitReason(null));
    }
}
