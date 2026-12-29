using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Partners;
using GroceryPOS.Domain.Promotions;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Domain.Tests;

/// <summary>Promotions applied on an invoice (<see cref="Sale.ApplyPromotions"/>) and what they mean for totals and returns.</summary>
public class SalePromotionTests
{
    private static readonly DateTime Monday10 = new(2026, 12, 28, 10, 0, 0);
    private static readonly PromotionSchedule Week = PromotionSchedule.Create(new DateOnly(2026, 12, 28), new DateOnly(2027, 1, 3));

    private static readonly Catalog.Product Milk = TestData.Product(1, 32_000, 26_000, name: "Sữa TH 1L");
    private static readonly Catalog.Product Noodles = TestData.Product(2, 4_000, 3_200, name: "Mì Hảo Hảo");
    private static readonly Catalog.Product Eggs = TestData.Product(3, 3_500, 2_800, name: "Trứng gà");

    private static PromotionRule MilkAt(decimal price, PromotionSchedule? schedule = null) =>
        new(1, "KM0001", "Tuần lễ sữa", PromotionType.SpecialPrice, schedule ?? Week, [PromotionItemSpec.Discounted(Milk.Id, price)]);

    private static PromotionRule BuyTwoNoodlesGetAnEgg() =>
        new(2, "KM0002", "Mua 2 mì tặng 1 trứng", PromotionType.BuyXGetY, Week,
            [PromotionItemSpec.Buy(Noodles.Id, 2), PromotionItemSpec.Gift(Eggs.Id, 1)]);

    private static PromotionRule NoodlesTwoForOne() =>
        new(3, "KM0003", "Mua 2 tặng 1", PromotionType.BuyXGetY, Week,
            [PromotionItemSpec.Buy(Noodles.Id, 2), PromotionItemSpec.Gift(Noodles.Id, 1)]);

    private static Sale NewSale(params PromotionRule[] rules)
    {
        var sale = new Sale("HD001", 1, TestData.Now);
        sale.ApplyPromotions(rules, Monday10);
        return sale;
    }

    private static void Pay(Sale sale, Customer? customer = null)
    {
        if (customer is not null)
        {
            sale.AttachCustomer(customer);
        }

        sale.AddPayment(PaymentMethod.Cash, sale.Total);
        sale.Complete(TestData.Now, LoyaltyPolicy.Default);
    }

    [Fact]
    public void Promotional_price_is_kept_on_the_line_and_counts_in_every_total()
    {
        var sale = NewSale(MilkAt(28_000));
        var line = sale.AddItem(Milk, 3);
        sale.AddItem(Noodles, 2);

        Assert.Equal(12_000m, line.PromotionDiscount);
        Assert.Equal((1, "KM0001", "Tuần lễ sữa"), (line.PromotionId!.Value, line.PromotionCode, line.PromotionName));
        Assert.Equal(84_000m, line.NetAmount);
        Assert.Equal(104_000m, sale.GrossAmount);
        Assert.Equal(0m, sale.LineDiscountTotal); // promotions are not the cashier's discounts
        Assert.Equal(12_000m, sale.PromotionDiscountTotal);
        Assert.Equal(92_000m, sale.Total);
        Assert.Equal(12_000m, sale.TotalDiscount);
        var summary = Assert.Single(sale.PromotionSummary());
        Assert.Equal(new SalePromotionSummary(1, "KM0001", "Tuần lễ sữa", 12_000), summary);
    }

    [Fact]
    public void Every_change_of_the_lines_prices_the_promotions_again()
    {
        var sale = NewSale(NoodlesTwoForOne());
        var line = sale.AddItem(Noodles, 2);
        Assert.Equal(0m, sale.PromotionDiscountTotal);

        sale.AddItem(Noodles); // 3 gói: 1 free
        Assert.Equal(4_000m, line.PromotionDiscount);

        sale.ChangeQuantity(line, 6); // 2 free
        Assert.Equal(8_000m, sale.PromotionDiscountTotal);

        sale.ChangeQuantity(line, 5); // still only 1 whole set of 3… plus 2: 1 free
        Assert.Equal(4_000m, sale.PromotionDiscountTotal);

        sale.ChangeQuantity(line, 1);
        Assert.Equal(0m, line.PromotionDiscount);
        Assert.Null(line.PromotionId);
    }

    [Fact]
    public void A_manual_line_discount_replaces_the_promotion_and_removing_it_brings_the_promotion_back()
    {
        var sale = NewSale(MilkAt(28_000));
        var line = sale.AddItem(Milk, 2);

        sale.SetLineDiscount(line, Discount.Percent(5));
        Assert.Equal(0m, line.PromotionDiscount);
        Assert.Null(line.PromotionCode);
        Assert.Equal(3_200m, line.LineDiscountAmount);
        Assert.Equal(60_800m, sale.Total);

        sale.SetLineDiscount(line, Discount.None);
        Assert.Equal(8_000m, line.PromotionDiscount);
        Assert.Equal(56_000m, sale.Total);
    }

    [Fact]
    public void Outside_its_hours_a_promotion_does_not_apply()
    {
        var evening = PromotionSchedule.Create(new DateOnly(2026, 12, 28), new DateOnly(2027, 1, 3), startTime: new TimeOnly(17, 0), endTime: new TimeOnly(19, 0));
        var sale = new Sale("HD001", 1, TestData.Now);
        sale.ApplyPromotions([MilkAt(28_000, evening)], Monday10);
        sale.AddItem(Milk);
        Assert.Equal(32_000m, sale.Total);

        sale.ApplyPromotions([MilkAt(28_000, evening)], Monday10.AddHours(8)); // 18:00
        Assert.Equal(28_000m, sale.Total);
    }

    [Fact]
    public void Invoice_discount_and_points_come_off_the_promoted_amount_and_lines_still_add_up_to_the_total()
    {
        var customer = TestData.Customer(points: 100);
        var sale = NewSale(MilkAt(28_000), BuyTwoNoodlesGetAnEgg());
        sale.AddItem(Milk, 3);    // 96.000 − 12.000
        sale.AddItem(Noodles, 4); // 16.000
        sale.AddItem(Eggs, 3);    // 10.500, 2 trứng free → 7.000 off shared with 4 gói
        sale.SetInvoiceDiscount(Discount.Percent(10));
        sale.AttachCustomer(customer);
        sale.RedeemPoints(10, LoyaltyPolicy.Default);

        Assert.Equal(19_000m, sale.PromotionDiscountTotal);
        Assert.Equal(103_500m, sale.Subtotal);
        Assert.Equal(10_350m, sale.InvoiceDiscountAmount);
        Assert.Equal(sale.Total, sale.Lines.Sum(l => l.FinalAmount));
        Assert.Equal(sale.GrossAmount - sale.Total, sale.TotalDiscount);
        Assert.All(sale.Lines, l => Assert.True(l.FinalAmount >= 0));
    }

    [Fact]
    public void Returning_a_promoted_line_refunds_what_was_paid_not_the_shelf_price()
    {
        var sale = NewSale(MilkAt(28_000));
        var milk = sale.AddItem(Milk, 3);
        Pay(sale);

        var first = SaleReturn.Create("TH1", sale, 1, TestData.Now, "Hỏng", PaymentMethod.Cash, [new ReturnItem(milk, 1)]);
        Assert.Equal(28_000m, first.RefundTotal);

        var rest = SaleReturn.Create("TH2", sale, 1, TestData.Now, "Hỏng", PaymentMethod.Cash, [new ReturnItem(milk, 2)]);
        Assert.Equal(56_000m, rest.RefundTotal);
        Assert.Equal(sale.Total, sale.RefundedTotal);
    }

    [Fact]
    public void Returning_only_the_goods_bought_for_a_gift_does_not_refund_the_gift()
    {
        // 2 gói (8.000 ₫) + 1 trứng free: 8.000 ₫ paid for the lot.
        var sale = NewSale(BuyTwoNoodlesGetAnEgg());
        var noodles = sale.AddItem(Noodles, 2);
        var egg = sale.AddItem(Eggs, 1);
        Pay(sale);
        Assert.Equal(8_000m, sale.Total);
        Assert.Equal((2_435m, 1_065m), (noodles.PromotionDiscount, egg.PromotionDiscount)); // 3.500 ₫ shared by value

        var back = SaleReturn.Create("TH1", sale, 1, TestData.Now, "Đổi ý", PaymentMethod.Cash, [new ReturnItem(noodles, 2)]);
        Assert.Equal(5_565m, back.RefundTotal); // not 8.000 ₫: the customer keeps an egg worth its share

        var gift = SaleReturn.Create("TH2", sale, 1, TestData.Now, "Đổi ý", PaymentMethod.Cash, [new ReturnItem(egg, 1)]);
        Assert.Equal(2_435m, gift.RefundTotal);
        Assert.Equal(sale.Total, sale.RefundedTotal);
    }

    [Fact]
    public void A_completed_invoice_keeps_its_promotions_and_no_longer_reprices()
    {
        var sale = NewSale(MilkAt(28_000));
        sale.AddItem(Milk, 2);
        Pay(sale);

        Assert.Throws<DomainException>(() => sale.ApplyPromotions([MilkAt(20_000)], Monday10));
        Assert.Equal(56_000m, sale.Total);
        Assert.Equal(8_000m, sale.PromotionDiscountTotal);
    }

    [Fact]
    public void Without_promotions_given_nothing_changes()
    {
        var sale = new Sale("HD001", 1, TestData.Now);
        var line = sale.AddItem(Milk, 2);
        Assert.Equal(0m, line.PromotionDiscount);
        Assert.False(line.HasPromotion);
        Assert.Empty(sale.PromotionSummary());

        sale.ApplyPromotions([], Monday10);
        Assert.Equal(64_000m, sale.Total);
    }

    [Fact]
    public void Profit_and_vat_follow_the_promoted_amount()
    {
        var milk = TestData.Product(4, 32_000, 26_000, Catalog.VatRate.Five, "Sữa 5%");
        var sale = new Sale("HD001", 1, TestData.Now);
        sale.ApplyPromotions([new PromotionRule(9, "KM0009", "Sữa", PromotionType.SpecialPrice, Week, [PromotionItemSpec.Discounted(4, 27_300)])], Monday10);
        var line = sale.AddItem(milk, 1);

        Assert.Equal(27_300m, line.FinalAmount);
        Assert.Equal(1_300m, line.VatAmount);
        Assert.Equal(0m, line.Profit); // 27.300 − 1.300 VAT − 26.000 cost
    }
}
