using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Purchasing;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Sales;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Purchasing;

namespace GroceryPOS.Presentation.Tests;

/// <summary>Trả nợ nhà cung cấp (phiếu chi) dialog.</summary>
public sealed class SupplierPaymentPresenterTests
{
    private sealed class FakePaymentView : RecordingView, ISupplierPaymentView
    {
        public decimal? Typed { get; set; }
        public List<string> AmountErrors { get; } = new();
        public int Renders { get; private set; }
        public SupplierPaymentPresenter? Presenter { get; set; }

        public decimal CommitAmount() => Typed ?? Presenter!.Draft.Amount;

        public void ShowAmountError(string message) => AmountErrors.Add(message);

        public void Render()
        {
            Renders++;
            Typed = null; // the box now shows the presenter's amount
        }
    }

    private static SupplierPayableDto Vinamilk(decimal debt) => new(7, "NCC0007", "Vinamilk", "0901234567", debt);

    private static SupplierPaymentDto Paid(SupplierPaymentRequest r, decimal before) => new(
        1, "PC261130-0001", r.SupplierId, "Vinamilk", r.Amount, r.Method, r.Method == PaymentMethod.Cash ? "Tiền mặt" : "Chuyển khoản",
        DateTimeOffset.UnixEpoch, r.Reference, r.Note, before, before - r.Amount, false, null, null);

    private static (TestHost Host, SupplierPaymentPresenter Presenter, FakePaymentView View) Open(decimal debt, decimal? storedDebt = null)
    {
        var host = new TestHost(Permissions.SupplierPaymentsManage);
        host.SupplierPayments.Payables.Add(Vinamilk(storedDebt ?? debt));
        host.SupplierPayments.OnPay = r => Paid(r, storedDebt ?? debt);
        var presenter = host.Get<SupplierPaymentPresenter>().For(Vinamilk(debt));
        var view = new FakePaymentView { Presenter = presenter };
        presenter.Attach(view);
        return (host, presenter, view);
    }

    [Fact]
    public void Shows_the_debt_prefills_it_and_offers_half()
    {
        var (host, presenter, _) = Open(2_500_000);
        using var _host = host;

        Assert.Equal("Trả nợ nhà cung cấp – Vinamilk", presenter.Title);
        Assert.Equal("NCC0007 – Vinamilk", presenter.HeaderLine);
        Assert.Equal($"Công nợ hiện tại: {Vnd.Format(2_500_000)}", presenter.DebtLine);
        Assert.Equal(2_500_000, presenter.MaxAmount);
        Assert.Equal($"Trả một nửa ({Vnd.Format(1_250_000)})", presenter.HalfChipText);
        Assert.Equal(("Sau khi trả: hết nợ nhà cung cấp.", Tone.Success), presenter.After);

        presenter.PayHalf();
        Assert.Equal(Tone.Normal, presenter.After.Tone);
        presenter.SetAmount(3_000_000);
        Assert.Equal(Tone.Danger, presenter.After.Tone);
        presenter.PayAll();
        Assert.Equal(2_500_000, presenter.Draft.Amount);
    }

    [Fact]
    public async Task Pays_by_transfer_with_the_debt_that_was_shown()
    {
        var (host, presenter, view) = Open(800_000);
        using var _host = host;
        presenter.SetMethodIndex(1);
        presenter.SetReference(" FT2611300001 ");
        presenter.SetNote("HĐ tháng 11");
        view.Typed = 300_000;

        Assert.Null(await presenter.SaveAsync());

        Assert.Equal(
            new SupplierPaymentRequest(7, 300_000, PaymentMethod.BankTransfer, "FT2611300001", "HĐ tháng 11", ExpectedDebt: 800_000),
            host.SupplierPayments.Pays.Single());
        Assert.Equal("PC261130-0001", presenter.Payment!.Code);
        Assert.Contains("chuyển khoản", view.Questions.Single());
        Assert.False(presenter.DebtRefreshed);
    }

    [Fact]
    public async Task Blocked_amount_marks_the_box_and_does_not_ask()
    {
        var (host, presenter, view) = Open(800_000);
        using var _host = host;
        view.Typed = 0;

        Assert.Equal(string.Empty, await presenter.SaveAsync());

        Assert.Equal("Số tiền phải lớn hơn 0.", view.AmountErrors.Single());
        Assert.Empty(view.Questions);
        Assert.Empty(host.SupplierPayments.Pays);
    }

    [Fact]
    public async Task Declining_the_confirmation_keeps_the_dialog_open()
    {
        var (host, presenter, view) = Open(800_000);
        using var _host = host;
        view.ConfirmAnswer = false;

        Assert.Equal(string.Empty, await presenter.SaveAsync());
        Assert.Empty(host.SupplierPayments.Pays);
        Assert.Null(presenter.Payment);
    }

    [Fact]
    public async Task Debt_changed_on_another_machine_is_shown_before_confirming_and_pay_all_follows_it()
    {
        // Opened at 800.000; a receipt on credit raised it to 1.100.000 meanwhile.
        var (host, presenter, view) = Open(800_000, storedDebt: 1_100_000);
        using var _host = host;

        var banner = await presenter.SaveAsync();

        Assert.Contains($"từ {Vnd.Format(800_000)} thành {Vnd.Format(1_100_000)}", banner);
        Assert.Empty(view.Questions); // nothing confirmed on the old number
        Assert.Empty(host.SupplierPayments.Pays);
        Assert.Equal(1, view.Renders);
        Assert.True(presenter.DebtRefreshed);
        Assert.Equal(1_100_000, presenter.Draft.Amount);
        Assert.Equal($"Công nợ hiện tại: {Vnd.Format(1_100_000)}", presenter.DebtLine);

        // Second press: unchanged now, pays the whole new debt.
        Assert.Null(await presenter.SaveAsync());
        Assert.Equal(new SupplierPaymentRequest(7, 1_100_000, ExpectedDebt: 1_100_000), host.SupplierPayments.Pays.Single());
    }

    [Fact]
    public async Task Typed_amount_above_a_lowered_debt_is_kept_and_blocked_next_time()
    {
        var (host, presenter, view) = Open(800_000, storedDebt: 500_000);
        using var _host = host;
        view.Typed = 600_000;

        Assert.Contains("thành " + Vnd.Format(500_000), await presenter.SaveAsync());
        Assert.Equal(600_000, presenter.Draft.Amount);
        Assert.Equal(Tone.Danger, presenter.After.Tone);

        Assert.Equal(string.Empty, await presenter.SaveAsync());
        Assert.Equal($"Không được vượt quá công nợ {Vnd.Format(500_000)}.", view.AmountErrors.Single());
        Assert.Empty(host.SupplierPayments.Pays);
    }

    [Fact]
    public async Task Debt_paid_off_elsewhere_says_so()
    {
        var (host, presenter, _) = Open(800_000);
        using var _host = host;
        host.SupplierPayments.Payables.Clear(); // no longer in the payables list

        var banner = await presenter.SaveAsync();

        Assert.StartsWith("Vinamilk không còn công nợ", banner);
        Assert.Equal(0, presenter.MaxAmount);
        Assert.Empty(host.SupplierPayments.Pays);
    }

    [Fact]
    public async Task Change_in_the_last_second_is_caught_by_the_service_and_refreshed()
    {
        var (host, presenter, view) = Open(800_000);
        using var _host = host;
        host.SupplierPayments.OnPay = r =>
        {
            host.SupplierPayments.Payables[0] = Vinamilk(650_000); // another counter paid 150.000 just now
            return SupplierDebtErrors.DebtChanged(r.ExpectedDebt!.Value, 650_000);
        };

        var banner = await presenter.SaveAsync();

        Assert.Contains($"thành {Vnd.Format(650_000)}", banner);
        Assert.Equal(650_000, presenter.Draft.Amount);
        Assert.Equal(1, view.Renders);
        Assert.Null(presenter.Payment);
    }

    [Fact]
    public async Task Other_failures_go_to_the_banner_and_an_unreadable_list_does_not_block()
    {
        var (host, presenter, _) = Open(800_000);
        using var _host = host;
        host.SupplierPayments.FailPayablesWith = new Error("db", "Mất kết nối cơ sở dữ liệu.");
        host.SupplierPayments.OnPay = _ => SupplierDebtErrors.PaymentForbidden;

        Assert.Equal(SupplierDebtErrors.PaymentForbidden.Message, await presenter.SaveAsync());
        Assert.Equal(800_000, host.SupplierPayments.Pays.Single().ExpectedDebt);
    }
}
