using GroceryPOS.Domain.Promotions;

namespace GroceryPOS.Domain.Tests;

public class PromotionEngineTests
{
    private const int Coca = 1;   // 10.000 ₫/lon, thùng 24 lon 220.000 ₫
    private const int Mi = 2;     // 4.000 ₫/gói
    private const int Trung = 3;  // 3.500 ₫/quả

    private static readonly DateTime Now = new(2026, 12, 28, 10, 0, 0); // Monday, store time
    private static readonly PromotionSchedule Week = PromotionSchedule.Create(new DateOnly(2026, 12, 28), new DateOnly(2027, 1, 3));

    private static PromotionRule Special(int id, params (int Product, decimal Price)[] items) =>
        new(id, $"KM{id:0000}", $"Giá KM {id}", PromotionType.SpecialPrice, Week,
            items.Select(i => PromotionItemSpec.Discounted(i.Product, i.Price)).ToList());

    private static PromotionRule BuyGet(int id, int buyProduct, int x, int giftProduct, int y) =>
        new(id, $"KM{id:0000}", $"Mua {x} tặng {y}", PromotionType.BuyXGetY, Week,
            [PromotionItemSpec.Buy(buyProduct, x), PromotionItemSpec.Gift(giftProduct, y)]);

    private static PromotionRule Combo(int id, decimal price, params (int Product, int Quantity)[] parts) =>
        new(id, $"KM{id:0000}", $"Combo {id}", PromotionType.ComboPrice, Week,
            parts.Select(p => PromotionItemSpec.ComboPart(p.Product, p.Quantity)).ToList(), price);

    private static PricingLine Cans(decimal quantity, bool manual = false) => new(Coca, quantity, quantity * 10_000, manual);

    private static PricingLine Case(int cases) => new(Coca, 24 * cases, 220_000 * cases);

    private static PricingLine Noodles(decimal quantity) => new(Mi, quantity, quantity * 4_000);

    private static PricingLine Eggs(decimal quantity) => new(Trung, quantity, quantity * 3_500);

    private static PromotionPricing Price(IReadOnlyList<PricingLine> lines, params PromotionRule[] rules) =>
        PromotionEngine.Apply(lines, rules, Now);

    [Fact]
    public void Special_price_charges_base_quantity_times_the_promotional_price()
    {
        var result = Price([Cans(3)], Special(1, (Coca, 8_000)));

        Assert.Equal(6_000m, result.LineDiscounts[0]);
        Assert.Equal(1, result.LinePromotionIds[0]);
        var applied = Assert.Single(result.Applied);
        Assert.Equal(("KM0001", 6_000m), (applied.Code, applied.Discount));
    }

    [Fact]
    public void Special_price_counts_cans_and_cases_together_and_spreads_the_saving_to_the_dong()
    {
        // 26 lon × 8.500 = 221.000 ₫ instead of 20.000 + 220.000 ₫.
        var result = Price([Cans(2), Case(1)], Special(1, (Coca, 8_500)));

        Assert.Equal([1_583m, 17_417m], result.LineDiscounts);
        Assert.Equal(19_000m, result.TotalDiscount);
    }

    [Fact]
    public void A_case_already_cheaper_than_the_promotional_price_keeps_its_own_price()
    {
        // 24 × 9.500 = 228.000 ₫ > 220.000 ₫.
        var result = Price([Case(1)], Special(1, (Coca, 9_500)));

        Assert.Equal(0m, result.TotalDiscount);
        Assert.Empty(result.Applied);
        Assert.Null(result.LinePromotionIds[0]);
    }

    [Fact]
    public void A_line_with_a_manual_discount_never_gets_a_promotion()
    {
        var result = Price([Cans(2, manual: true), Cans(1)], Special(1, (Coca, 8_000)));

        Assert.Equal([0m, 2_000m], result.LineDiscounts);
        Assert.Equal([null, 1], result.LinePromotionIds);
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(3, 10_000)]
    [InlineData(5, 10_000)]
    [InlineData(6, 20_000)]
    [InlineData(7, 20_000)]
    public void Buy_two_get_one_of_the_same_product_makes_every_third_unit_free(int cans, decimal expected)
    {
        var result = Price([Cans(cans)], BuyGet(1, Coca, 2, Coca, 1));

        Assert.Equal(expected, result.TotalDiscount);
        Assert.Equal(expected == 0 ? 0 : expected / 10_000, result.Applied.SingleOrDefault()?.FreeQuantity ?? 0);
    }

    [Fact]
    public void Free_units_are_valued_at_the_average_price_paid_so_a_case_does_not_give_away_more_than_it_costs()
    {
        // 1 thùng = 24 lon at 9.166,67 ₫: mua 2 tặng 1 → 8 lon free = 73.333 ₫ (not 8 × 10.000 ₫).
        var result = Price([Case(1)], BuyGet(1, Coca, 2, Coca, 1));
        Assert.Equal(73_333m, result.TotalDiscount);
    }

    [Fact]
    public void Gift_of_another_product_is_limited_to_what_is_in_the_cart()
    {
        // Mua 2 mì tặng 1 trứng: 5 gói earn 2 trứng, only 1 trứng taken.
        var result = Price([Noodles(5), Eggs(1)], BuyGet(7, Mi, 2, Trung, 1));

        // The 3.500 ₫ saving is shared by the 2 gói that earned the gift (8.000 ₫) and the egg, by value.
        Assert.Equal([2_435m, 1_065m], result.LineDiscounts);
        Assert.Equal(3_500m, result.TotalDiscount);
        Assert.Equal([7, 7], result.LinePromotionIds); // the bought noodles belong to the promotion too
        var applied = Assert.Single(result.Applied);
        Assert.Equal([0, 1], applied.LineIndexes);
        Assert.Equal(1m, applied.FreeQuantity);

        Assert.Equal(0m, Price([Noodles(5)], BuyGet(7, Mi, 2, Trung, 1)).TotalDiscount); // gift not scanned
        Assert.Equal(0m, Price([Noodles(1), Eggs(1)], BuyGet(7, Mi, 2, Trung, 1)).TotalDiscount); // not enough bought
    }

    [Fact]
    public void Gift_saving_is_shared_only_with_the_units_bought_to_earn_it()
    {
        // 5 gói earn 2 trứng, 2 trứng taken: the 4 gói used (16.000 ₫) and the gifts (7.000 ₫) share the 7.000 ₫ saving.
        var result = Price([Noodles(5), Eggs(2)], BuyGet(7, Mi, 2, Trung, 1));

        Assert.Equal(7_000m, result.TotalDiscount);
        Assert.Equal([4_870m, 2_130m], result.LineDiscounts);
        Assert.Equal(2m, Assert.Single(result.Applied).FreeQuantity);
    }

    [Theory]
    [InlineData(2.9, 0)]
    [InlineData(3.5, 1)]
    public void Weighed_goods_count_whole_units_only(decimal kg, decimal freeKg)
    {
        var rice = new PricingLine(9, kg, kg * 20_000);
        var result = Price([rice], BuyGet(1, 9, 2, 9, 1));
        Assert.Equal(freeKg * 20_000, result.TotalDiscount);
    }

    [Fact]
    public void Combo_price_applies_to_whole_combos_and_spreads_the_saving_by_value()
    {
        // 1 mì + 1 trứng = 6.000 ₫ (lẻ 7.500 ₫); 3 mì + 2 trứng → 2 combos, saving 3.000 ₫.
        var result = Price([Noodles(3), Eggs(2)], Combo(1, 6_000, (Mi, 1), (Trung, 1)));

        Assert.Equal([1_600m, 1_400m], result.LineDiscounts);
        Assert.Equal(2, Assert.Single(result.Applied).Sets);
        Assert.Equal(0m, Price([Noodles(3)], Combo(1, 6_000, (Mi, 1), (Trung, 1))).TotalDiscount);
    }

    [Fact]
    public void Multi_buy_of_one_product_is_a_combo()
    {
        // 3 gói 10.000 ₫: 7 gói → 2 sets at 10.000 instead of 12.000 ₫, the 7th at full price.
        var result = Price([Noodles(7)], Combo(1, 10_000, (Mi, 3)));
        Assert.Equal(4_000m, result.TotalDiscount);
    }

    [Fact]
    public void Each_product_gets_only_its_best_promotion()
    {
        // Coca: giá KM 9.000 saves 6.000 ₫ on 6 lon, mua 2 tặng 1 saves 20.000 ₫.
        var result = Price([Cans(6)], Special(1, (Coca, 9_000)), BuyGet(2, Coca, 2, Coca, 1));

        Assert.Equal(20_000m, result.TotalDiscount);
        Assert.Equal(2, Assert.Single(result.Applied).PromotionId);
    }

    [Fact]
    public void A_combo_wins_over_a_smaller_single_saving_and_blocks_it_on_its_products()
    {
        // Mì giá KM 3.800 saves 800 ₫ on 4 gói; combo mì + trứng 5.000 saves 2 × 2.500 = 5.000 ₫.
        var result = Price([Noodles(4), Eggs(2)], Special(1, (Mi, 3_800)), Combo(2, 5_000, (Mi, 1), (Trung, 1)));

        Assert.Equal(5_000m, result.TotalDiscount);
        Assert.Equal([2, 2], result.LinePromotionIds);
    }

    [Fact]
    public void Special_price_on_several_products_is_reported_as_one_promotion()
    {
        var result = Price([Cans(2), Noodles(1), Eggs(1)], Special(1, (Coca, 9_000), (Mi, 3_500)));

        var applied = Assert.Single(result.Applied);
        Assert.Equal(2_500m, applied.Discount);
        Assert.Equal([0, 1], applied.LineIndexes);
        Assert.Null(result.LinePromotionIds[2]);
    }

    [Fact]
    public void Promotions_outside_their_days_or_hours_do_not_apply()
    {
        var happyHour = Special(1, (Coca, 8_000)) with
        {
            Schedule = PromotionSchedule.Create(new DateOnly(2026, 12, 28), new DateOnly(2027, 1, 3), PromotionDays.Every,
                new TimeOnly(17, 0), new TimeOnly(19, 0)),
        };
        Assert.Equal(0m, PromotionEngine.Apply([Cans(3)], [happyHour], Now).TotalDiscount);
        Assert.Equal(6_000m, PromotionEngine.Apply([Cans(3)], [happyHour], Now.Date.AddHours(17.5)).TotalDiscount);
    }

    [Fact]
    public void Empty_cart_and_zero_lines_get_nothing()
    {
        Assert.Equal(0m, Price([], Special(1, (Coca, 8_000))).TotalDiscount);
        var result = Price([new PricingLine(Coca, 2, 0)], Special(1, (Coca, 8_000)));
        Assert.Equal(0m, result.TotalDiscount);
    }

    [Fact]
    public void Ties_go_to_the_older_promotion_whatever_the_order()
    {
        var result = Price([Cans(2)], Special(5, (Coca, 9_000)), Special(3, (Coca, 9_000)));
        Assert.Equal(3, Assert.Single(result.Applied).PromotionId);
    }

    [Fact]
    public void Random_carts_reconcile_to_the_dong_and_do_not_depend_on_line_order()
    {
        var rules = new[]
        {
            Special(1, (Coca, 8_700), (Mi, 3_900)),
            BuyGet(2, Coca, 3, Coca, 1),
            BuyGet(3, Mi, 2, Trung, 1),
            Combo(4, 6_500, (Mi, 1), (Trung, 1)),
            Combo(5, 11_000, (Trung, 4)),
        };
        var random = new Random(20261227);
        for (var run = 0; run < 500; run++)
        {
            var lines = new List<PricingLine>();
            for (var i = random.Next(1, 7); i > 0; i--)
            {
                lines.Add(random.Next(5) switch
                {
                    0 => Cans(random.Next(1, 30), manual: random.Next(6) == 0),
                    1 => Case(random.Next(1, 3)),
                    2 => Noodles(random.Next(1, 12)),
                    3 => Eggs(random.Next(1, 12)),
                    _ => new PricingLine(Mi, random.Next(1, 5), random.Next(1, 5) * 3_333),
                });
            }

            var result = PromotionEngine.Apply(lines, rules, Now);
            Assert.Equal(result.TotalDiscount, result.Applied.Sum(a => a.Discount));
            for (var i = 0; i < lines.Count; i++)
            {
                Assert.InRange(result.LineDiscounts[i], 0, lines[i].GrossAmount);
                Assert.Equal(decimal.Truncate(result.LineDiscounts[i]), result.LineDiscounts[i]);
                Assert.True(result.LineDiscounts[i] == 0 || result.LinePromotionIds[i] is not null);
                if (lines[i].HasManualDiscount)
                {
                    Assert.Null(result.LinePromotionIds[i]);
                }
            }

            // Every product takes part in at most one promotion.
            foreach (var product in lines.Select((l, i) => (l.ProductId, Id: result.LinePromotionIds[i])).Where(x => x.Id is not null).GroupBy(x => x.ProductId))
            {
                Assert.Single(product.Select(x => x.Id).Distinct());
            }

            var reversed = PromotionEngine.Apply(lines.AsEnumerable().Reverse().ToList(), rules, Now);
            Assert.Equal(result.TotalDiscount, reversed.TotalDiscount);
        }
    }
}
