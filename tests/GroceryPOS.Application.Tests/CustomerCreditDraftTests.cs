using GroceryPOS.Application.Partners;
using GroceryPOS.Domain.Sales;
using Xunit;

namespace GroceryPOS.Application.Tests;

public sealed class CustomerCollectionDraftTests
{
    private static CustomerCreditDto Lan(decimal debt, decimal limit = 1_000_000) =>
        new(1, "KH000001", "Chị Lan", null, limit, debt, Math.Max(0, limit - debt), true);

    [Fact]
    public void Starts_with_the_whole_debt_in_cash_and_settles_it()
    {
        var draft = new CustomerCollectionDraft(Lan(350_000));

        Assert.Equal(350_000, draft.Amount);
        Assert.Equal(PaymentMethod.Cash, draft.Method);
        Assert.True(draft.SettlesDebt);
        Assert.Equal("Sau khi thu: khách hết nợ.", draft.AfterText);
        Assert.Equal("Tiền mặt được cộng vào két của ca đang mở.", draft.MethodHint);
        Assert.Equal("Lập phiếu thu 350.000 ₫ (tiền mặt) – Chị Lan trả nợ?\nSau phiếu thu này khách hết nợ.", draft.ConfirmText);
    }

    [Theory]
    [InlineData(350_000, 175_000)]
    [InlineData(125_500, 63_000)]
    [InlineData(1_500, 750)]
    [InlineData(0, 0)]
    public void Half_is_rounded_to_thousands(decimal debt, decimal half) =>
        Assert.Equal(half, new CustomerCollectionDraft(Lan(debt)).HalfAmount);

    [Fact]
    public void Blocks_zero_and_more_than_the_debt()
    {
        var draft = new CustomerCollectionDraft(Lan(350_000));
        draft.SetAmount(0);
        Assert.Equal("Số tiền phải lớn hơn 0.", draft.Blocker);
        draft.SetAmount(400_000);
        Assert.Equal("Không được vượt quá công nợ 350.000 ₫.", draft.Blocker);
        Assert.True(draft.BuildRequest().IsFailure);
        draft.SetAmount(100_000);
        Assert.Equal("Khách còn nợ: 250.000 ₫", draft.AfterText);
        Assert.True(draft.CanSave);
    }

    [Fact]
    public void Collect_all_follows_a_new_debt_but_a_typed_amount_is_kept()
    {
        var all = new CustomerCollectionDraft(Lan(350_000));
        Assert.True(all.RefreshDebt(Lan(420_000)));
        Assert.Equal(420_000, all.Amount);

        var typed = new CustomerCollectionDraft(Lan(350_000));
        typed.SetAmount(100_000);
        Assert.True(typed.RefreshDebt(Lan(80_000)));
        Assert.Equal(100_000, typed.Amount);
        Assert.NotNull(typed.Blocker);
        Assert.False(typed.RefreshDebt(Lan(80_000)));
        Assert.Throws<ArgumentException>(() => typed.RefreshDebt(Lan(80_000) with { CustomerId = 2 }));
    }

    [Fact]
    public void Transfer_request_carries_the_debt_it_saw()
    {
        var draft = new CustomerCollectionDraft(Lan(350_000));
        draft.SetMethod(PaymentMethod.BankTransfer);
        draft.SetReference("  ");
        draft.SetNote(" trả nợ tháng 11 ");

        var request = draft.BuildRequest().Value;

        Assert.Equal(new CustomerPaymentRequest(1, 350_000, PaymentMethod.BankTransfer, null, "trả nợ tháng 11", 350_000), request);
        Assert.Equal("Mã giao dịch chuyển khoản", draft.ReferencePlaceholder);
        Assert.Throws<ArgumentOutOfRangeException>(() => draft.SetMethod(PaymentMethod.Card));
    }
}

public sealed class CustomerCreditDraftTests
{
    private static CustomerCreditDto Lan(decimal limit, decimal debt) =>
        new(1, "KH000001", "Chị Lan", null, limit, debt, Math.Max(0, limit - debt), true);

    [Fact]
    public void Starts_unchanged_with_the_current_position()
    {
        var draft = new CustomerCreditDraft(Lan(1_000_000, 350_000));

        Assert.False(draft.HasChanges);
        Assert.False(draft.CanSave);
        Assert.Equal("Hạn mức 1.000.000 ₫ · đang nợ 350.000 ₫ · còn được nợ 650.000 ₫", draft.CurrentLine);
        Assert.Equal(("Sau khi lưu: nợ 350.000 ₫ · còn được nợ 650.000 ₫", false), draft.Preview);
        Assert.Equal("Chưa cho mua ghi nợ · đang nợ 0 ₫", new CustomerCreditDraft(Lan(0, 0)).CurrentLine);
    }

    [Fact]
    public void Adjustment_needs_an_amount_and_a_reason_and_cannot_lower_below_zero()
    {
        var draft = new CustomerCreditDraft(Lan(1_000_000, 350_000));
        draft.SetMode(DebtAdjustmentMode.Decrease);
        Assert.Equal("Nhập số tiền điều chỉnh lớn hơn 0.", draft.AmountBlocker);
        Assert.Equal("Vui lòng nhập lý do điều chỉnh công nợ.", draft.ReasonBlocker);
        Assert.Equal(CustomerCreditDraft.DecreaseReasons, draft.ReasonSuggestions);

        draft.SetAdjustAmount(400_000);
        draft.SetReason("  Ghi nhầm công nợ ");
        Assert.Equal("Không thể giảm nhiều hơn công nợ hiện tại (350.000 ₫).", draft.AmountBlocker);

        draft.SetAdjustAmount(50_000);
        Assert.True(draft.CanSave);
        Assert.Equal(-50_000, draft.Change);
        Assert.Equal(300_000, draft.DebtAfter);
        Assert.Equal("Giảm nợ 50.000 ₫: 350.000 ₫ → 300.000 ₫. Lý do: Ghi nhầm công nợ.\nLưu thay đổi?", draft.ConfirmText);
    }

    [Fact]
    public void Nợ_cũ_above_the_limit_warns_in_the_preview()
    {
        var draft = new CustomerCreditDraft(Lan(500_000, 350_000));
        draft.SetMode(DebtAdjustmentMode.Increase);
        draft.SetAdjustAmount(300_000);
        draft.SetReason("Nợ cũ chuyển từ sổ tay");

        Assert.Equal(CustomerCreditDraft.IncreaseReasons, draft.ReasonSuggestions);
        Assert.Equal(("Công nợ 650.000 ₫ vượt hạn mức 500.000 ₫ – chỉ bán ghi nợ lại khi khách trả bớt.", true), draft.Preview);
        Assert.True(draft.CanSave); // allowed: old debt is a fact, the limit only blocks new sales on account
    }

    [Fact]
    public void Limit_zero_turns_credit_off_and_says_what_remains_owed()
    {
        var draft = new CustomerCreditDraft(Lan(1_000_000, 350_000));
        draft.SetLimit(0);

        Assert.True(draft.LimitChanged);
        Assert.Equal(("Hạn mức 0 ₫: khách không mua ghi nợ được nữa, vẫn còn nợ 350.000 ₫.", true), draft.Preview);
        Assert.Equal("Tắt bán ghi nợ cho Chị Lan (hạn mức 1.000.000 ₫ → 0 ₫).\nLưu thay đổi?", draft.ConfirmText);
        Assert.Equal(("Hạn mức 0 ₫: khách không được mua ghi nợ.", false), new CustomerCreditDraft(Lan(0, 0)).Preview);
    }

    [Fact]
    public void Limit_and_adjustment_together_list_both_changes()
    {
        var draft = new CustomerCreditDraft(Lan(0, 0));
        draft.SetLimit(2_000_000.4m);
        draft.SetMode(DebtAdjustmentMode.Increase);
        draft.SetAdjustAmount(450_000);
        draft.SetReason("Nợ cũ chuyển từ sổ tay");

        Assert.Equal(2_000_000, draft.Limit);
        Assert.Equal(1_550_000, draft.AvailableAfter);
        Assert.Equal(
            "Hạn mức ghi nợ của Chị Lan: 0 ₫ → 2.000.000 ₫.\nGhi thêm nợ 450.000 ₫: 0 ₫ → 450.000 ₫. Lý do: Nợ cũ chuyển từ sổ tay.\nLưu thay đổi?",
            draft.ConfirmText);
        Assert.Throws<ArgumentOutOfRangeException>(() => draft.SetMode((DebtAdjustmentMode)9));
    }
}
