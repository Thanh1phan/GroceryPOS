using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Partners;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Domain.Tests;

/// <summary>Customer returns of single cans (lon) from an invoice line sold by the case (thùng of 24).</summary>
public class SaleReturnBaseUnitTests
{
    private static int _code;

    private static string NextCode() => $"TH261226-{++_code:0000}";

    /// <summary>2 thùng Tiger (24 lon, 340.000 ₫ a case, cost 12.500 ₫ a can) + 1 gói mì 5.000 ₫ = 685.000 ₫.</summary>
    private static (Sale Sale, SaleLine Beer, SaleLine Noodles) CaseSale(Customer? customer = null, int redeem = 0)
    {
        var beer = new Product("BIA01", "Bia Tiger lon 330ml", 1, "lon", costPrice: 12_500, sellPrice: 15_000, VatRate.Ten).WithId(1);
        beer.SetUnits([new("thùng", 24, 340_000, "BEER-CASE")]);
        var sale = new Sale("HD261226-0001", cashierId: 1, TestData.Now).WithId(10);
        var line = sale.AddItem(beer, 2, beer.Units.Single(u => u.Name == "thùng")).WithId(101);
        var noodles = sale.AddItem(TestData.Product(2, 5_000m, costPrice: 3_500m, name: "Mì gói"), 1).WithId(102);
        if (customer is not null)
        {
            sale.AttachCustomer(customer);
            if (redeem > 0)
            {
                sale.RedeemPoints(redeem, LoyaltyPolicy.Default);
            }
        }

        sale.AddPayment(PaymentMethod.Cash, 700_000m);
        sale.Complete(TestData.Now, LoyaltyPolicy.Default);
        return (sale, line, noodles);
    }

    private static SaleReturn Return(Sale sale, params ReturnItem[] items) =>
        SaleReturn.Create(NextCode(), sale, userId: 2, TestData.Now.AddDays(1), "Lon móp", PaymentMethod.Cash, items);

    [Fact]
    public void Single_cans_from_a_case_refund_their_share_and_are_recorded_in_the_base_unit()
    {
        var (sale, beer, _) = CaseSale();

        var result = Return(sale, new ReturnItem(beer, 5, BaseUnit: "lon"));

        var line = Assert.Single(result.Lines);
        Assert.Equal("lon", line.Unit);
        Assert.Equal(1, line.UnitFactor);
        Assert.Equal(5m, line.Quantity);
        Assert.Equal(5m, line.BaseQuantity);
        Assert.Equal(12_500m, line.UnitCost);
        Assert.Equal(12_500m, line.BaseUnitCost);
        Assert.Equal(62_500m, line.CostAmount);
        Assert.Equal(70_833m, line.RefundAmount); // 680.000 × 5 / 48
        Assert.Equal(5m, beer.ReturnedBaseQuantity);
        Assert.Equal(43m, beer.RemainingBaseQuantity);
        Assert.Equal(43m / 24m, beer.RemainingQuantity);
        Assert.False(beer.IsFullyReturned);
        Assert.True(sale.HasReturns);
    }

    [Fact]
    public void Cans_and_cases_returned_in_turns_refund_the_line_to_the_dong_and_restock_every_can_once()
    {
        var (sale, beer, _) = CaseSale();

        var cans = Return(sale, new ReturnItem(beer, 5, BaseUnit: "lon"));
        var aCase = Return(sale, new ReturnItem(beer, 1));
        var rest = Return(sale, new ReturnItem(beer, 19, BaseUnit: "lon"));

        Assert.Equal(24m, aCase.Lines[0].BaseQuantity);
        Assert.Equal("thùng", aCase.Lines[0].Unit);
        Assert.Equal(340_000m, aCase.Lines[0].RefundAmount);
        Assert.Equal(680_000m, cans.RefundTotal + aCase.RefundTotal + rest.RefundTotal);
        Assert.Equal(48m, cans.Lines[0].BaseQuantity + aCase.Lines[0].BaseQuantity + rest.Lines[0].BaseQuantity);
        Assert.Equal(600_000m, cans.RestockedCost + aCase.RestockedCost + rest.RestockedCost); // 48 × 12.500
        Assert.True(beer.IsFullyReturned);
        Assert.Equal(0m, beer.RemainingBaseQuantity);
    }

    [Fact]
    public void More_cans_than_are_left_are_refused_with_what_is_left_in_cans_and_nothing_changes()
    {
        var (sale, beer, _) = CaseSale();
        Return(sale, new ReturnItem(beer, 29, BaseUnit: "lon"));

        var ex = Assert.Throws<DomainException>(() => Return(sale, new ReturnItem(beer, 20, BaseUnit: "lon")));

        Assert.Contains("tối đa 19 lon", ex.Message);
        Assert.Equal(29m, beer.ReturnedBaseQuantity);
    }

    [Fact]
    public void A_whole_case_when_fewer_cans_are_left_is_refused_with_a_hint_to_return_cans()
    {
        var (sale, beer, _) = CaseSale();
        Return(sale, new ReturnItem(beer, 29, BaseUnit: "lon"));

        var ex = Assert.Throws<DomainException>(() => Return(sale, new ReturnItem(beer, 1)));

        Assert.Contains("19 đơn vị lẻ (chưa đủ 1 thùng)", ex.Message);
    }

    [Fact]
    public void Cases_and_loose_cans_left_are_both_named_when_too_many_cases_are_asked()
    {
        var (sale, beer, _) = CaseSale();
        Return(sale, new ReturnItem(beer, 5, BaseUnit: "lon"));

        var ex = Assert.Throws<DomainException>(() => Return(sale, new ReturnItem(beer, 2)));

        Assert.Contains("1 thùng và 19 đơn vị lẻ", ex.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(0.0004)]
    public void Zero_negative_or_rounded_away_can_counts_are_refused(decimal quantity)
    {
        var (sale, beer, _) = CaseSale();

        var ex = Assert.Throws<DomainException>(() => Return(sale, new ReturnItem(beer, quantity, BaseUnit: "lon")));

        Assert.Equal("return.quantity", ex.Code);
        Assert.Equal(0m, beer.ReturnedBaseQuantity);
    }

    [Fact]
    public void A_base_unit_on_a_line_sold_in_its_base_unit_changes_nothing()
    {
        var (sale, _, noodles) = CaseSale();

        var result = Return(sale, new ReturnItem(noodles, 1, BaseUnit: "gói lẻ"));

        Assert.Equal("cái", result.Lines[0].Unit);
        Assert.Equal(5_000m, result.RefundTotal);
        Assert.True(noodles.IsFullyReturned);
    }

    [Fact]
    public void Blank_base_unit_means_the_unit_sold()
    {
        var (sale, beer, _) = CaseSale();

        var result = Return(sale, new ReturnItem(beer, 1, BaseUnit: "  "));

        Assert.Equal("thùng", result.Lines[0].Unit);
        Assert.Equal(24m, result.Lines[0].BaseQuantity);
    }

    [Fact]
    public void Returning_every_can_left_gives_back_redeemed_points_and_takes_back_all_earned_points()
    {
        var member = TestData.Customer(points: 500);
        var (sale, beer, noodles) = CaseSale(member, redeem: 100);

        var first = Return(sale, new ReturnItem(beer, 47, BaseUnit: "lon"), new ReturnItem(noodles, 1));
        var last = Return(sale, new ReturnItem(beer, 1, BaseUnit: "lon"));

        Assert.Equal(0, first.PointsRestored);
        Assert.Equal(100, last.PointsRestored);
        Assert.Equal(sale.PointsEarned, first.PointsReversed + last.PointsReversed);
        Assert.Equal(sale.Total, first.RefundTotal + last.RefundTotal);
        Assert.True(sale.IsFullyReturned);
    }

    [Fact]
    public void Refund_preview_in_cans_matches_what_the_return_refunds()
    {
        var (sale, beer, _) = CaseSale();

        var preview = beer.RefundFor(7, inBaseUnit: true);
        var result = Return(sale, new ReturnItem(beer, 7, BaseUnit: "lon"));

        Assert.Equal(preview, result.RefundTotal);
        Assert.Equal(99_167m, preview); // 680.000 × 7 / 48
    }

    [Fact]
    public void Voiding_is_refused_after_a_can_came_back()
    {
        var (sale, beer, _) = CaseSale();
        Return(sale, new ReturnItem(beer, 1, BaseUnit: "lon"));

        Assert.Throws<DomainException>(() => sale.Void(TestData.Now.AddDays(1), userId: 1, "Nhầm"));
    }
}
