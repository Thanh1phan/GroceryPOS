using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Sales;
using GroceryPOS.Domain.Sales;
using Xunit;

namespace GroceryPOS.Application.Tests;

public sealed class DiscountDraftTests
{
    [Fact]
    public void Starts_in_percent_without_discount()
    {
        var draft = new DiscountDraft(52_300, null);

        Assert.Equal(DiscountKind.Percent, draft.Mode);
        Assert.Equal(0, draft.Value);
        Assert.Null(draft.Result);
        Assert.False(draft.HadDiscount);
        Assert.Equal("Không giảm giá.", draft.Preview);
        Assert.Equal($"Áp dụng trên: {Vnd.Format(52_300)}", draft.BaseText);
    }

    [Fact]
    public void Opens_on_the_current_amount_discount()
    {
        var draft = new DiscountDraft(52_300, DiscountInput.Amount(2_300));

        Assert.Equal(DiscountKind.Amount, draft.Mode);
        Assert.Equal(1, draft.ModeIndex);
        Assert.Equal(2_300, draft.Value);
        Assert.True(draft.HadDiscount);
        Assert.Equal("₫", draft.Suffix);
        Assert.Equal(0, draft.DecimalPlaces);
        Assert.Equal(52_300, draft.Maximum);
    }

    [Fact]
    public void Percent_preview_matches_the_domain_rounding()
    {
        var draft = new DiscountDraft(52_300, null);
        draft.SetValue(10);

        Assert.Equal(5_230, draft.DiscountAmount);
        Assert.Equal(Discount.Percent(10).AmountOn(52_300), draft.DiscountAmount);
        Assert.Equal(47_070, draft.AmountAfter);
        Assert.Equal($"Giảm {Vnd.Format(5_230)} → còn {Vnd.Format(47_070)}", draft.Preview);
        Assert.Equal(DiscountInput.Percent(10), draft.Result);
    }

    [Fact]
    public void Amount_preview_shows_the_share()
    {
        var draft = new DiscountDraft(40_000, DiscountInput.Amount(4_000));

        Assert.Equal($"Giảm {Vnd.Format(4_000)} (10%) → còn {Vnd.Format(36_000)}", draft.Preview);
    }

    [Fact]
    public void Switching_mode_keeps_the_discount_amount()
    {
        var draft = new DiscountDraft(52_000, null);
        draft.SetValue(10);

        draft.SetMode(DiscountKind.Amount);
        Assert.Equal(5_200, draft.Value);
        Assert.Equal(5_200, draft.DiscountAmount);

        draft.SetValue(13_000);
        draft.SetModeIndex(0);
        Assert.Equal(25, draft.Value);
        Assert.Equal(13_000, draft.DiscountAmount);
    }

    [Fact]
    public void Switching_mode_without_a_discount_stays_at_zero()
    {
        var draft = new DiscountDraft(52_000, null);

        draft.SetMode(DiscountKind.Amount);

        Assert.Equal(0, draft.Value);
        Assert.Equal(DiscountKind.Amount, draft.Mode);
    }

    [Fact]
    public void Value_is_rounded_and_clamped_to_the_mode()
    {
        var draft = new DiscountDraft(30_000, null);

        draft.SetValue(150);
        Assert.Equal(100, draft.Value);
        draft.SetValue(12.345m);
        Assert.Equal(12.35m, draft.Value);
        draft.SetValue(-5);
        Assert.Equal(0, draft.Value);

        draft.SetMode(DiscountKind.Amount);
        draft.SetValue(45_000);
        Assert.Equal(30_000, draft.Value);
        draft.SetValue(1_234.6m);
        Assert.Equal(1_235, draft.Value);
    }

    [Fact]
    public void Chips_offer_percentages_and_rounding_down_the_odd_part()
    {
        var draft = new DiscountDraft(52_300, null);

        var chips = draft.Chips;

        Assert.Equal(["5%", "10%", "20%", $"Bớt lẻ: còn {Vnd.Format(52_000)}", $"Bớt lẻ: còn {Vnd.Format(50_000)}"], chips.Select(c => c.Text));
        Assert.Equal(DiscountInput.Amount(300), chips[3].Discount);
        Assert.Equal(DiscountInput.Amount(2_300), chips[4].Discount);
    }

    [Theory]
    [InlineData(52_000, 1)] // already round to 1.000: only the 10.000 chip (2.000)
    [InlineData(50_000, 0)] // round: no "bớt lẻ"
    [InlineData(800, 0)] // the odd part would be everything
    [InlineData(7_500, 1)] // 500 off; 10.000 rounding would take it all
    public void Rounding_chips_only_when_they_leave_something_to_pay(int baseAmount, int expected)
    {
        var draft = new DiscountDraft(baseAmount, null);

        Assert.Equal(expected, draft.Chips.Count(c => c.Text.StartsWith("Bớt lẻ", StringComparison.Ordinal)));
    }

    [Fact]
    public void No_chips_on_an_empty_base()
    {
        Assert.Empty(new DiscountDraft(0, null).Chips);
    }

    [Fact]
    public void Applying_a_chip_switches_the_mode()
    {
        var draft = new DiscountDraft(52_300, null);

        draft.Apply(draft.Chips.Last());

        Assert.Equal(DiscountKind.Amount, draft.Mode);
        Assert.Equal(50_000, draft.AmountAfter);

        draft.Apply(draft.Chips[1]);
        Assert.Equal(DiscountKind.Percent, draft.Mode);
        Assert.Equal(10, draft.Value);
    }

    [Fact]
    public void Large_discounts_are_flagged()
    {
        var draft = new DiscountDraft(20_000, null);
        draft.SetValue(49);
        Assert.False(draft.IsLarge);

        draft.SetValue(50);
        Assert.True(draft.IsLarge);
        Assert.Contains("vui lòng kiểm tra lại", draft.Preview, StringComparison.Ordinal);
    }

    [Fact]
    public void Clear_removes_the_discount()
    {
        var draft = new DiscountDraft(20_000, DiscountInput.Percent(5));

        draft.Clear();

        Assert.Null(draft.Result);
        Assert.Equal(0, draft.DiscountAmount);
    }
}
