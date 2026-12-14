using InventorySystem.InventoryService.Correlation;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace InventorySystem.InventoryService.Tests;

/// <summary>
/// Kiểm thử CorrelationIdMiddleware của Inventory: quy tắc nhận mã từ metadata x-correlation-id
/// (giống Order Service) và middleware luôn chuyển tiếp lời gọi.
/// </summary>
public sealed class CorrelationIdMiddlewareTests
{
    [Theory]
    [InlineData("abc")]
    [InlineData("0193a1b2c3d4e5f60718293a4b5c6d7e")]
    [InlineData("worker-0193a1b2c3d4e5f60718293a4b5c6d7e")]
    [InlineData("demo-1_A.b:2")]
    public void IsValid_NhanMaHopLe(string value)
    {
        Assert.True(CorrelationIdMiddleware.IsValid(value));
    }

    [Theory]
    [InlineData("")]
    [InlineData("co khoang trang")]
    [InlineData("a/b")]
    [InlineData("a;b")]
    [InlineData("có-dấu")]
    public void IsValid_TuChoiMaKhongHopLe(string value)
    {
        Assert.False(CorrelationIdMiddleware.IsValid(value));
    }

    [Fact]
    public void IsValid_GioiHanDoDaiVaNull()
    {
        Assert.False(CorrelationIdMiddleware.IsValid(null));
        Assert.True(CorrelationIdMiddleware.IsValid(new string('a', CorrelationIdMiddleware.MaxLength)));
        Assert.False(CorrelationIdMiddleware.IsValid(new string('a', CorrelationIdMiddleware.MaxLength + 1)));
    }

    [Theory]
    [InlineData("tu-order-1")]
    [InlineData("khong hop le")]
    [InlineData("")]
    public async Task Middleware_LuonChuyenTiepLoiGoi(string incoming)
    {
        var context = new DefaultHttpContext();
        if (incoming.Length > 0)
        {
            context.Request.Headers[CorrelationIdMiddleware.MetadataKey] = incoming;
        }

        var called = false;
        var middleware = new CorrelationIdMiddleware(
            _ =>
            {
                called = true;
                return Task.CompletedTask;
            },
            NullLogger<CorrelationIdMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        Assert.True(called);
    }
}
