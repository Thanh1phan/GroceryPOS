using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Promotions;

namespace GroceryPOS.Domain.Tests;

public class PromotionScheduleTests
{
    private static readonly DateOnly Mon = new(2026, 12, 28);

    [Fact]
    public void Covers_dates_inclusive_days_and_hours_with_end_time_excluded()
    {
        // Thứ 7 + CN, 17:00–19:00, from Mon 28/12 to Sun 10/01.
        var schedule = PromotionSchedule.Create(Mon, Mon.AddDays(13), PromotionDays.Saturday | PromotionDays.Sunday,
            new TimeOnly(17, 0), new TimeOnly(19, 0));

        Assert.False(schedule.Covers(new DateTime(2027, 1, 2, 16, 59, 59)));
        Assert.True(schedule.Covers(new DateTime(2027, 1, 2, 17, 0, 0)));
        Assert.True(schedule.Covers(new DateTime(2027, 1, 3, 18, 59, 59)));
        Assert.False(schedule.Covers(new DateTime(2027, 1, 3, 19, 0, 0)));
        Assert.False(schedule.Covers(new DateTime(2026, 12, 31, 18, 0, 0))); // Thursday
        Assert.True(schedule.Covers(new DateTime(2027, 1, 10, 17, 30, 0))); // last day included
        Assert.False(schedule.Covers(new DateTime(2027, 1, 16, 17, 30, 0))); // after the end
        Assert.False(schedule.Covers(new DateTime(2026, 12, 27, 17, 30, 0))); // Sunday before the start
    }

    [Fact]
    public void Whole_days_without_hours_cover_midnight_to_midnight()
    {
        var schedule = PromotionSchedule.Create(Mon, Mon);
        Assert.True(schedule.Covers(Mon.ToDateTime(TimeOnly.MinValue)));
        Assert.True(schedule.Covers(Mon.ToDateTime(new TimeOnly(23, 59, 59))));
        Assert.False(schedule.Covers(Mon.AddDays(1).ToDateTime(TimeOnly.MinValue)));
    }

    [Fact]
    public void All_days_is_stored_as_every_day_and_seconds_are_dropped()
    {
        var schedule = PromotionSchedule.Create(Mon, Mon.AddDays(6), PromotionDays.All, new TimeOnly(8, 0, 30), new TimeOnly(9, 0, 45));
        Assert.Equal(PromotionDays.Every, schedule.Days);
        Assert.Equal(new TimeOnly(8, 0), schedule.StartTime);
        Assert.Equal(new TimeOnly(9, 0), schedule.EndTime);
    }

    [Theory]
    [InlineData(-1, null, null, "promotion.dates")]
    [InlineData(366, null, null, "promotion.dates")]
    [InlineData(5, 10, null, "promotion.hours")]
    [InlineData(5, 10, 10, "promotion.hours")]
    [InlineData(5, 22, 2, "promotion.hours")]
    public void Rejects_bad_dates_and_hours(int days, int? fromHour, int? toHour, string code)
    {
        var ex = Assert.Throws<DomainException>(() => PromotionSchedule.Create(Mon, Mon.AddDays(days), PromotionDays.Every,
            fromHour is null ? null : new TimeOnly(fromHour.Value, 0), toHour is null ? null : new TimeOnly(toHour.Value, 0)));
        Assert.Equal(code, ex.Code);
    }

    [Fact]
    public void Rejects_days_of_week_that_never_occur_in_the_range()
    {
        // Mon–Wed only, but the promotion is for Saturdays.
        var ex = Assert.Throws<DomainException>(() => PromotionSchedule.Create(Mon, Mon.AddDays(2), PromotionDays.Saturday));
        Assert.Equal("promotion.days", ex.Code);
        Assert.Throws<DomainException>(() => PromotionSchedule.Create(Mon, Mon, (PromotionDays)128));
    }

    [Fact]
    public void Describe_reads_like_the_screen()
    {
        var schedule = PromotionSchedule.Create(Mon, Mon.AddDays(13), PromotionDays.Saturday | PromotionDays.Sunday,
            new TimeOnly(17, 0), new TimeOnly(19, 0));
        Assert.Equal("28/12/2026 – 10/01/2027 · T7, CN · 17:00–19:00", schedule.Describe());
        Assert.Equal("28/12/2026", PromotionSchedule.Create(Mon, Mon).Describe());
    }
}

public class PromotionTests
{
    private static readonly TimeSpan Vn = TimeSpan.FromHours(7);
    private static readonly PromotionSchedule Week = PromotionSchedule.Create(new DateOnly(2026, 12, 28), new DateOnly(2027, 1, 3));

    private static DateTimeOffset At(int month, int day, int hour = 9) =>
        new(month == 12 ? 2026 : 2027, month, day, hour, 0, 0, Vn);

    private static Promotion SpecialPrice() =>
        new("km0001", " Tuần lễ sữa ", PromotionType.SpecialPrice, Week, [PromotionItemSpec.Discounted(1, 28_000), PromotionItemSpec.Discounted(2, 9_000)]);

    [Fact]
    public void Creates_with_upper_case_code_trimmed_name_and_items()
    {
        var promotion = SpecialPrice();
        Assert.Equal("KM0001", promotion.Code);
        Assert.Equal("Tuần lễ sữa", promotion.Name);
        Assert.Equal([28_000m, 9_000m], promotion.Items.Select(i => i.Price!.Value));
        Assert.Null(promotion.ComboPrice);
    }

    [Fact]
    public void Status_follows_store_dates_and_stop()
    {
        var promotion = SpecialPrice();
        Assert.Equal(PromotionStatus.Upcoming, promotion.StatusAt(At(12, 27, 23), Vn));
        // 28/12 00:30 in Vietnam is still 27/12 in UTC: the store calendar decides.
        Assert.Equal(PromotionStatus.Running, promotion.StatusAt(new DateTimeOffset(2026, 12, 27, 17, 30, 0, TimeSpan.Zero), Vn));
        Assert.Equal(PromotionStatus.Running, promotion.StatusAt(At(1, 3, 23), Vn));
        Assert.Equal(PromotionStatus.Ended, promotion.StatusAt(At(1, 4, 0), Vn));

        promotion.Stop(At(12, 30), Vn, "quanly");
        Assert.Equal(PromotionStatus.Stopped, promotion.StatusAt(At(12, 30), Vn));
        Assert.False(promotion.AppliesAt(At(12, 31), Vn));
        Assert.Equal("quanly", promotion.StoppedBy);
    }

    [Fact]
    public void Stop_twice_or_after_the_end_is_refused_and_a_stopped_promotion_cannot_be_edited()
    {
        var ended = SpecialPrice();
        Assert.Equal("promotion.ended", Assert.Throws<DomainException>(() => ended.Stop(At(1, 5), Vn, null)).Code);

        var promotion = SpecialPrice();
        promotion.Stop(At(12, 27), Vn, null); // upcoming: cancelled
        Assert.Equal("promotion.stopped", Assert.Throws<DomainException>(() => promotion.Stop(At(12, 28), Vn, null)).Code);
        Assert.Equal("promotion.stopped", Assert.Throws<DomainException>(
            () => promotion.Update("Mới", Week, [PromotionItemSpec.Discounted(1, 27_000)])).Code);
    }

    [Fact]
    public void Update_replaces_items_but_keeps_code_and_type()
    {
        var promotion = SpecialPrice();
        promotion.Update("Sữa tươi", Week, [PromotionItemSpec.Discounted(3, 15_000)], comboPrice: 99, note: "  ");
        Assert.Equal(("KM0001", PromotionType.SpecialPrice, "Sữa tươi"), (promotion.Code, promotion.Type, promotion.Name));
        Assert.Equal(3, Assert.Single(promotion.Items).ProductId);
        Assert.Null(promotion.ComboPrice); // only combos have one
        Assert.Null(promotion.Note);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(12_500.5)]
    public void Special_price_must_be_positive_whole_dong(decimal price)
    {
        Assert.Throws<DomainException>(() =>
            new Promotion("KM1", "X", PromotionType.SpecialPrice, Week, [PromotionItemSpec.Discounted(1, price)]));
    }

    [Fact]
    public void Item_rules_per_type()
    {
        // Same product twice.
        Assert.Throws<DomainException>(() => new Promotion("KM1", "X", PromotionType.SpecialPrice, Week,
            [PromotionItemSpec.Discounted(1, 10), PromotionItemSpec.Discounted(1, 9)]));
        // No items.
        Assert.Throws<DomainException>(() => new Promotion("KM1", "X", PromotionType.SpecialPrice, Week, []));
        // Buy X get Y needs exactly one of each.
        Assert.Throws<DomainException>(() => new Promotion("KM1", "X", PromotionType.BuyXGetY, Week, [PromotionItemSpec.Buy(1, 2)]));
        Assert.Throws<DomainException>(() => new Promotion("KM1", "X", PromotionType.BuyXGetY, Week,
            [PromotionItemSpec.Buy(1, 0), PromotionItemSpec.Gift(1, 1)]));
        // Combo: one unit is no combo, price required and whole.
        Assert.Throws<DomainException>(() => new Promotion("KM1", "X", PromotionType.ComboPrice, Week, [PromotionItemSpec.ComboPart(1, 1)], 10_000));
        Assert.Throws<DomainException>(() => new Promotion("KM1", "X", PromotionType.ComboPrice, Week, [PromotionItemSpec.ComboPart(1, 3)], null));
        Assert.Throws<DomainException>(() => new Promotion("KM1", "X", PromotionType.ComboPrice, Week, [PromotionItemSpec.ComboPart(1, 3)], 9_999.5m));
        Assert.Throws<DomainException>(() => new Promotion("KM1", "X", PromotionType.ComboPrice, Week,
            [PromotionItemSpec.ComboPart(1, 1), PromotionItemSpec.Discounted(2, 5_000)], 10_000));

        var multiBuy = new Promotion("KM1", "3 gói 20k", PromotionType.ComboPrice, Week, [PromotionItemSpec.ComboPart(1, 3)], 20_000);
        Assert.Equal(20_000m, multiBuy.ComboPrice);
        var buyTwoGetOne = new Promotion("KM2", "Mua 2 tặng 1", PromotionType.BuyXGetY, Week,
            [PromotionItemSpec.Buy(1, 2), new PromotionItemSpec(1, PromotionItemRole.Gift, 1, Price: 5_000)]);
        Assert.All(buyTwoGetOne.Items, i => Assert.Null(i.Price));
    }

    [Fact]
    public void Rule_snapshot_carries_everything_the_engine_needs()
    {
        var rule = SpecialPrice().ToRule();
        Assert.Equal(("KM0001", PromotionType.SpecialPrice), (rule.Code, rule.Type));
        Assert.Equal(2, rule.Items.Count);
        Assert.Same(Week, rule.Schedule);
    }
}
