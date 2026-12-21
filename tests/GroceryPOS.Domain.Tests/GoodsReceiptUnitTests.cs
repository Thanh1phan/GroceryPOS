using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Partners;
using GroceryPOS.Domain.Purchasing;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Domain.Tests;

/// <summary>Receiving goods by the thùng / lốc: amounts per case, stock and moving-average cost per can.</summary>
public class GoodsReceiptUnitTests
{
    private static Product Beer(decimal stock = 0)
    {
        var beer = new Product("BIA01", "Bia Tiger lon 330ml", 1, "lon", costPrice: 10_000, sellPrice: 15_000, VatRate.Ten).WithId(1);
        beer.SetUnits([new("lốc", 6, 88_000, "BEER-PACK"), new("thùng", 24, 340_000, "BEER-CASE")]);
        if (stock > 0)
        {
            var seed = new GoodsReceipt("PN0", supplierId: 1, createdById: 2, TestData.Now.AddDays(-1));
            seed.AddLine(beer, stock, 10_000);
            seed.Complete(new Dictionary<int, Product> { [1] = beer }, TestData.Now.AddDays(-1), 2);
        }

        return beer;
    }

    private static GoodsReceipt NewReceipt() => new("PN261221-0001", supplierId: 1, createdById: 2, TestData.Now);

    [Fact]
    public void A_case_line_keeps_the_case_price_and_snapshots_the_factor()
    {
        var receipt = NewReceipt();

        var line = receipt.AddLine(Beer(), 2, 264_000, unit: " THÙNG ");

        Assert.Equal("thùng", line.Unit);
        Assert.Equal(24, line.UnitFactor);
        Assert.Equal("lon", line.BaseUnit);
        Assert.True(line.IsPack);
        Assert.Equal(528_000m, line.GrossAmount);
        Assert.Equal(48m, line.BaseQuantity);
        Assert.Equal(264_000m, line.EffectiveUnitCost);
        Assert.Equal(11_000m, line.EffectiveBaseUnitCost);
        Assert.Equal(48m, receipt.TotalBaseQuantity);
    }

    [Fact]
    public void The_base_unit_name_or_no_unit_means_the_base_unit()
    {
        var receipt = NewReceipt();
        var beer = Beer();

        var line = receipt.AddLine(beer, 10, 10_000, unit: "LON");

        Assert.False(line.IsPack);
        Assert.Equal(1, line.UnitFactor);
        Assert.Null(line.BaseUnit);
        Assert.Equal(10m, line.BaseQuantity);
        var unknown = Assert.Throws<DomainException>(() => NewReceipt().AddLine(beer, 1, 1_000, unit: "két"));
        Assert.Contains("không có đơn vị \"két\"", unknown.Message);
    }

    [Fact]
    public void Completing_moves_stock_and_average_cost_in_base_units()
    {
        var beer = Beer(stock: 24);                        // 24 lon at 10.000 ₫
        var receipt = NewReceipt();
        receipt.AddLine(beer, 2, 264_000, discountAmount: 24_000, unit: "thùng"); // 504.000 ₫ for 48 lon = 10.500 ₫
        receipt.SetDiscount(0);

        var posting = Assert.Single(receipt.Complete(new Dictionary<int, Product> { [1] = beer }, TestData.Now, 2));

        Assert.Equal(72m, beer.StockQuantity);
        Assert.Equal(48m, posting.Movement.Quantity);
        Assert.Equal(10_500m, posting.Movement.UnitCost);
        Assert.Equal(10_333m, beer.CostPrice);              // (24 × 10.000 + 48 × 10.500) / 72
    }

    [Fact]
    public void A_new_shelf_price_on_a_case_line_is_the_price_of_one_can()
    {
        var beer = Beer();
        var receipt = NewReceipt();
        receipt.AddLine(beer, 1, 264_000, newSellPrice: 16_000, unit: "thùng");

        receipt.Complete(new Dictionary<int, Product> { [1] = beer }, TestData.Now, 2);

        Assert.Equal(16_000m, beer.SellPrice);
        Assert.Equal(11_000m, beer.CostPrice);
    }

    [Fact]
    public void Completing_refuses_a_line_whose_pack_was_resized_or_removed()
    {
        var beer = Beer();
        var receipt = NewReceipt();
        receipt.AddLine(beer, 2, 264_000, unit: "thùng");
        beer.SetUnits([new("lốc", 6, 88_000), new("thùng", 20, 290_000)]);

        var resized = Assert.Throws<DomainException>(
            () => receipt.Complete(new Dictionary<int, Product> { [1] = beer }, TestData.Now, 2));
        Assert.Contains("đã thay đổi (phiếu ghi 24 lon)", resized.Message);
        Assert.True(receipt.IsDraft);
        Assert.Equal(0m, beer.StockQuantity);

        beer.SetUnits([]);
        Assert.Throws<DomainException>(() => receipt.Complete(new Dictionary<int, Product> { [1] = beer }, TestData.Now, 2));
    }

    [Fact]
    public void A_return_against_a_case_receipt_works_in_cans_at_the_landed_cost_per_can()
    {
        var beer = Beer();
        var receipt = NewReceipt().WithId(9);
        receipt.AddLine(beer, 2, 264_000, unit: "thùng");
        receipt.Complete(new Dictionary<int, Product> { [1] = beer }, TestData.Now, 2);
        var supplier = new Supplier("NCC01", "Công ty bia").WithId(1);
        supplier.AddDebt(receipt.DebtAmount);
        var products = new Dictionary<int, Product> { [1] = beer };

        var posting = SupplierReturn.Create(
            "TN1", supplier, receipt, new Dictionary<int, decimal>(), [new SupplierReturnItem(1, 6, null)], products,
            0, null, "Móp lon", null, TestData.Now.AddDays(1), 2);

        var line = Assert.Single(posting.Return.Lines);
        Assert.Equal(6m, line.Quantity);
        Assert.Equal(11_000m, line.UnitPrice);
        Assert.Equal(42m, beer.StockQuantity);

        var tooMany = Assert.Throws<DomainException>(() => SupplierReturn.Create(
            "TN2", supplier, receipt, new Dictionary<int, decimal> { [1] = 6 }, [new SupplierReturnItem(1, 43, null)], products,
            0, null, "Móp lon", null, TestData.Now.AddDays(1), 2));
        Assert.Contains("tối đa 42 lon", tooMany.Message);
    }
}
