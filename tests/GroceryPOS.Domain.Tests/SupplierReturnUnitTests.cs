using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Partners;
using GroceryPOS.Domain.Purchasing;

namespace GroceryPOS.Domain.Tests;

/// <summary>Returning goods to the supplier by the thùng / lốc: price per case, stock and cost in cans.</summary>
public class SupplierReturnUnitTests
{
    private static readonly IReadOnlyDictionary<int, decimal> NothingReturned = new Dictionary<int, decimal>();

    private readonly Supplier _supplier = new Supplier("NCC01", "Tổng đại lý bia").WithId(1);
    private readonly Product _beer;
    private readonly Dictionary<int, Product> _products;
    private readonly GoodsReceipt _receipt;

    public SupplierReturnUnitTests()
    {
        _beer = new Product("BIA01", "Bia Tiger lon 330ml", 1, "lon", costPrice: 0, sellPrice: 15_000, VatRate.Ten).WithId(1);
        _beer.SetUnits([new("lốc", 6, 88_000, "BEER-PACK"), new("thùng", 24, 340_000, "BEER-CASE")]);
        _products = new Dictionary<int, Product> { [1] = _beer };
        _receipt = new GoodsReceipt("PN261220-0001", supplierId: 1, createdById: 2, TestData.Now).WithId(9);
        _receipt.AddLine(_beer, 3, 264_010, unit: "thùng");          // 72 lon, 264.010 ₫ a case = 11.000 ₫ a can (rounded)
        _receipt.Complete(_products, TestData.Now, 2);
        _supplier.AddDebt(_receipt.DebtAmount);                        // 792.030
    }

    private SupplierReturnPosting Return(IReadOnlyList<SupplierReturnItem> items, GoodsReceipt? receipt, IReadOnlyDictionary<int, decimal>? returned = null) =>
        SupplierReturn.Create(
            "TN261222-0001",
            _supplier,
            receipt,
            returned ?? NothingReturned,
            items,
            _products,
            refundAmount: 0,
            refundMethod: null,
            "Hàng móp",
            note: null,
            TestData.Now.AddDays(1),
            userId: 5);

    [Fact]
    public void A_case_returned_against_a_case_receipt_is_priced_at_the_exact_case_cost_and_takes_cans_out()
    {
        var posting = Return([new SupplierReturnItem(1, 2, Unit: " THÙNG ")], _receipt);

        var line = Assert.Single(posting.Return.Lines);
        Assert.Equal("thùng", line.Unit);
        Assert.Equal(24, line.UnitFactor);
        Assert.Equal("lon", line.BaseUnit);
        Assert.True(line.IsPack);
        Assert.Equal(2m, line.Quantity);
        Assert.Equal(48m, line.BaseQuantity);
        Assert.Equal(264_010m, line.UnitPrice);
        Assert.Equal(528_020m, posting.Return.Total);
        Assert.Equal(11_000m, line.CostPrice);
        Assert.Equal(528_000m, line.CostValue);                     // 48 cans at the average cost per can
        Assert.Equal(24m, _beer.StockQuantity);
        Assert.Equal(-48m, Assert.Single(posting.Movements).Quantity);
    }

    [Fact]
    public void Another_pack_is_capped_from_the_landed_cost_per_can()
    {
        var posting = Return([new SupplierReturnItem(1, 1, Unit: "lốc")], _receipt);
        Assert.Equal(66_000m, Assert.Single(posting.Return.Lines).UnitPrice); // 6 × 11.000

        var ex = Assert.Throws<DomainException>(() => Return([new SupplierReturnItem(1, 1, UnitPrice: 66_001, Unit: "lốc")], _receipt));
        Assert.Contains("66.000", ex.Message);
        Assert.Contains("/ lốc", ex.Message);
    }

    [Fact]
    public void The_receipt_remainder_and_stock_are_checked_in_cans()
    {
        var returned = new Dictionary<int, decimal> { [1] = 50 };    // 22 cans left to return

        var ex = Assert.Throws<DomainException>(() => Return([new SupplierReturnItem(1, 1, Unit: "thùng")], _receipt, returned));
        Assert.Contains("tối đa 22 lon", ex.Message);

        var posting = Return([new SupplierReturnItem(1, 3, Unit: "lốc")], _receipt, returned); // 18 cans fit
        Assert.Equal(18m, Assert.Single(posting.Return.Lines).BaseQuantity);
        Assert.Equal(54m, _beer.StockQuantity);
    }

    [Fact]
    public void A_free_return_by_the_case_defaults_to_the_cost_of_a_case_and_refuses_more_than_stock()
    {
        var posting = Return([new SupplierReturnItem(1, 1, Unit: "thùng")], receipt: null);
        Assert.Equal(264_000m, Assert.Single(posting.Return.Lines).UnitPrice); // 24 × 11.000

        var ex = Assert.Throws<DomainException>(() => Return([new SupplierReturnItem(1, 3, Unit: "thùng")], receipt: null));
        Assert.Contains("cần 72 lon cho 3 thùng", ex.Message);
    }

    [Fact]
    public void An_unknown_unit_is_refused_and_the_base_unit_name_means_cans()
    {
        var ex = Assert.Throws<DomainException>(() => Return([new SupplierReturnItem(1, 1, Unit: "két")], _receipt));
        Assert.Contains("không có đơn vị \"két\"", ex.Message);

        var line = Assert.Single(Return([new SupplierReturnItem(1, 5, Unit: "LON")], _receipt).Return.Lines);
        Assert.False(line.IsPack);
        Assert.Equal(1, line.UnitFactor);
        Assert.Null(line.BaseUnit);
        Assert.Equal(11_000m, line.UnitPrice);
    }

    [Fact]
    public void Landed_cost_of_a_unit_is_exact_for_the_received_pack_and_per_can_otherwise()
    {
        var line = Assert.Single(_receipt.Lines);

        Assert.Equal(264_010m, line.LandedCostOf(24));
        Assert.Equal(11_000m, line.LandedCostOf(1));
        Assert.Equal(66_000m, line.LandedCostOf(6));
    }
}
