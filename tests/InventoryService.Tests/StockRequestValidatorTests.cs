using Grpc.Core;
using InventorySystem.Contracts.Inventory;
using InventorySystem.InventoryService.Services;

namespace InventorySystem.InventoryService.Tests;

/// <summary>
/// Kiểm thử StockRequestValidator: kiểm tra và gộp dòng hàng gửi tới CheckStock/ReserveStock, kiểm tra order_id.
/// </summary>
public sealed class StockRequestValidatorTests
{
    private static OrderLine Line(string productId, int quantity) => new() { ProductId = productId, Quantity = quantity };

    [Fact]
    public void MergeLines_GopDongTrungSanPham_CongDonSoLuongVaBoKhoangTrang()
    {
        var merged = StockRequestValidator.MergeLines([Line("P001", 2), Line(" P001 ", 3), Line("P002", 1)]);

        Assert.Equal(2, merged.Count);
        Assert.Equal(5, merged["P001"]);
        Assert.Equal(1, merged["P002"]);
    }

    [Fact]
    public void MergeLines_PhanBietHoaThuong()
    {
        // Mã sản phẩm so sánh chính xác (Ordinal), "p001" và "P001" là hai sản phẩm khác nhau.
        var merged = StockRequestValidator.MergeLines([Line("P001", 1), Line("p001", 1)]);

        Assert.Equal(2, merged.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void MergeLines_MaSanPhamTrong_InvalidArgument(string productId)
    {
        var ex = Assert.Throws<RpcException>(() => StockRequestValidator.MergeLines([Line(productId, 1)]));

        Assert.Equal(StatusCode.InvalidArgument, ex.StatusCode);
        Assert.Contains("product_id", ex.Status.Detail);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void MergeLines_SoLuongKhongDuong_InvalidArgumentNeuTenSanPham(int quantity)
    {
        var ex = Assert.Throws<RpcException>(() => StockRequestValidator.MergeLines([Line("P001", 1), Line("P002", quantity)]));

        Assert.Equal(StatusCode.InvalidArgument, ex.StatusCode);
        Assert.Contains("P002", ex.Status.Detail);
    }

    [Fact]
    public void MergeLines_DanhSachRong_InvalidArgument()
    {
        var ex = Assert.Throws<RpcException>(() => StockRequestValidator.MergeLines([]));

        Assert.Equal(StatusCode.InvalidArgument, ex.StatusCode);
        Assert.Contains("items", ex.Status.Detail);
    }

    [Fact]
    public void MergeLines_TongSoLuongVuotGioiHanInt_InvalidArgumentThayViOverflow()
    {
        // Trước đây cộng dồn bằng checked(...) ném OverflowException, client nhận mã Unknown
        // và Order Service coi là lỗi tạm thời rồi thử lại vô ích.
        var ex = Assert.Throws<RpcException>(() =>
            StockRequestValidator.MergeLines([Line("P001", int.MaxValue), Line("P001", 1)]));

        Assert.Equal(StatusCode.InvalidArgument, ex.StatusCode);
        Assert.Contains("P001", ex.Status.Detail);
    }

    [Fact]
    public void MergeLines_TongBangDungGioiHanInt_HopLe()
    {
        var merged = StockRequestValidator.MergeLines([Line("P001", int.MaxValue - 1), Line("P001", 1)]);

        Assert.Equal(int.MaxValue, merged["P001"]);
    }

    [Fact]
    public void RequireOrderId_BoKhoangTrangHaiDau()
    {
        Assert.Equal("abc-123", StockRequestValidator.RequireOrderId("  abc-123 "));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void RequireOrderId_Trong_InvalidArgument(string? orderId)
    {
        var ex = Assert.Throws<RpcException>(() => StockRequestValidator.RequireOrderId(orderId));

        Assert.Equal(StatusCode.InvalidArgument, ex.StatusCode);
        Assert.Contains("order_id", ex.Status.Detail);
    }

    [Fact]
    public void RequireOrderId_DaiToiDa64KyTu()
    {
        Assert.Equal(64, StockRequestValidator.RequireOrderId(new string('a', 64)).Length);

        var ex = Assert.Throws<RpcException>(() => StockRequestValidator.RequireOrderId(new string('a', 65)));
        Assert.Equal(StatusCode.InvalidArgument, ex.StatusCode);
    }
}
