using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Domain.Tests;

public class ProductUnitTests
{
    private static Product Beer()
    {
        var beer = new Product("BIA01", "Bia Tiger lon 330ml", 1, "lon", costPrice: 12_500, sellPrice: 15_000, VatRate.Ten);
        typeof(Entity).GetProperty(nameof(Entity.Id))!.SetValue(beer, 1);
        beer.SetBarcode("BEER-CAN");
        beer.SetUnits([new("thùng", 24, 340_000, "BEER-CASE"), new("lốc", 6, 88_000)]);
        return beer;
    }

    [Fact]
    public void Units_are_kept_smallest_first_and_found_by_name()
    {
        var beer = Beer();

        Assert.Equal(["lốc", "thùng"], beer.Units.Select(u => u.Name));
        Assert.Equal(24, beer.FindUnit(" THÙNG ")!.Factor);
        Assert.Null(beer.FindUnit("lon"));
    }

    [Fact]
    public void Setting_the_same_units_again_changes_nothing()
    {
        var beer = Beer();

        Assert.False(beer.SetUnits([new("lốc", 6, 88_000), new("thùng", 24, 340_000, "BEER-CASE")]));
        Assert.True(beer.SetUnits([new("lốc", 6, 89_000)]));
        Assert.Single(beer.Units);
    }

    public static TheoryData<ProductUnitSpec[]> InvalidUnits => new()
    {
        new ProductUnitSpec[] { new("", 6, 1_000) },
        new ProductUnitSpec[] { new("thùng", 1, 1_000) },
        new ProductUnitSpec[] { new("thùng", ProductUnit.MaxFactor + 1, 1_000) },
        new ProductUnitSpec[] { new("thùng", 24, -1) },
        new ProductUnitSpec[] { new("LON", 24, 1_000) },
        new ProductUnitSpec[] { new("thùng", 24, 1_000), new("Thùng", 12, 1_000) },
        new ProductUnitSpec[] { new("thùng", 24, 1_000), new("két", 24, 1_000) },
        new ProductUnitSpec[] { new("thùng", 24, 1_000, "BEER-CAN") },
        new ProductUnitSpec[] { new("thùng", 24, 1_000, "X-1"), new("lốc", 6, 1_000, "X-1") },
        new ProductUnitSpec[] { new("thùng", 24, 1_000, "8934673000011") }, // wrong check digit
        new ProductUnitSpec[] { new("a", 2, 1), new("b", 3, 1), new("c", 4, 1), new("d", 5, 1), new("e", 6, 1) },
    };

    [Theory]
    [MemberData(nameof(InvalidUnits))]
    public void Invalid_units_are_refused_and_the_old_ones_kept(ProductUnitSpec[] units)
    {
        var beer = Beer();

        Assert.Throws<DomainException>(() => beer.SetUnits(units));
        Assert.Equal(["lốc", "thùng"], beer.Units.Select(u => u.Name));
    }

    [Fact]
    public void Base_unit_and_barcode_cannot_collide_with_a_conversion_unit()
    {
        var beer = Beer();

        Assert.Throws<DomainException>(() => beer.UpdateInfo("Tên mới", 1, "thùng"));
        Assert.Equal("Bia Tiger lon 330ml", beer.Name);
        Assert.Throws<DomainException>(() => beer.SetBarcode("BEER-CASE"));
    }

    [Theory]
    [InlineData(2, 24, 48)]
    [InlineData(0.5, 24, 12)]
    [InlineData(0.042, 24, 1)] // one can out of a case
    [InlineData(0.083, 24, 2)]
    [InlineData(0.5, 25, 12.5)] // half a 25 kg sack
    [InlineData(1.234, 1, 1.234)]
    public void Quantities_convert_to_the_base_unit(double quantity, int factor, double expected) =>
        Assert.Equal((decimal)expected, ProductUnit.ToBaseQuantity((decimal)quantity, factor));

    [Fact]
    public void A_sale_line_takes_price_cost_barcode_and_stock_from_its_unit()
    {
        var beer = Beer();
        var sale = new Sale("HD1", 1, DateTimeOffset.UnixEpoch);

        var cans = sale.AddItem(beer, 3);
        var cases = sale.AddItem(beer, 1, beer.FindUnit("thùng"));
        Assert.Same(cases, sale.AddItem(beer, 1, beer.FindUnit("thùng")));

        Assert.Equal(2, sale.Lines.Count);
        Assert.Equal((1, "lon", 3m), (cans.UnitFactor, cans.Unit, cans.BaseQuantity));
        Assert.Equal((24, "thùng", 48m), (cases.UnitFactor, cases.Unit, cases.BaseQuantity));
        Assert.Equal("BEER-CASE", cases.Barcode);
        Assert.Equal(680_000m, cases.GrossAmount);
        Assert.Equal(600_000m, cases.CostAmount);
    }

    [Fact]
    public void A_unit_of_another_product_cannot_be_sold() =>
        Assert.Throws<DomainException>(() =>
            new Sale("HD1", 1, DateTimeOffset.UnixEpoch).AddItem(Beer(), 1, Beer().FindUnit("thùng")));
}
