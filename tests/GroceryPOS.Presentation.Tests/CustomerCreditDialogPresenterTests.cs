using GroceryPOS.Application.Common;
using GroceryPOS.Application.Partners;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Sales;
using GroceryPOS.Presentation.Partners;

namespace GroceryPOS.Presentation.Tests;

public sealed class CustomerCreditDialogPresenterTests
{
    private sealed class FakeCollectionView : RecordingView, ICustomerCollectionView
    {
        public decimal? TypedAmount { get; set; }
        public List<string> AmountErrors { get; } = new();
        public int Renders { get; private set; }
        public Func<decimal>? Amount { get; set; }

        public decimal CommitAmount() => TypedAmount ?? Amount?.Invoke() ?? 0;

        public void ShowAmountError(string message) => AmountErrors.Add(message);

        public void Render() => Renders++;
    }

    private sealed class FakeCreditView : RecordingView, ICustomerCreditView
    {
        public Dictionary<string, string?> FieldErrors { get; } = new();
        public int Commits { get; private set; }
        public int Renders { get; private set; }

        public void CommitInputs() => Commits++;

        public void ShowFieldError(string field, string? message) => FieldErrors[field] = message;

        public void Render() => Renders++;
    }

    private static CustomerCreditDto Lan(decimal limit = 1_000_000, decimal debt = 350_000) =>
        CustomerDebtPresenterTests.Credit(1, "Chị Lan", limit, debt);

    private static CustomerPaymentDto Paid(CustomerPaymentRequest r, decimal debtBefore) =>
        new(7, "PT261214-0007", r.CustomerId, "Chị Lan", r.Amount, r.Method, SaleLabels.Of(r.Method), DateTimeOffset.Now,
            r.Reference, r.Note, debtBefore, debtBefore - r.Amount, 1, false, null, null);

    private static (TestHost Host, CustomerCollectionPresenter Presenter, FakeCollectionView View) Collection(CustomerCreditDto? customer = null)
    {
        var host = new TestHost(Permissions.CustomerDebtCollect);
        var credit = customer ?? Lan();
        host.CustomerDebts.Credits[credit.CustomerId] = credit;
        var presenter = host.Get<CustomerCollectionPresenter>().For(credit);
        var view = new FakeCollectionView();
        view.Amount = () => presenter.Draft.Amount;
        presenter.Attach(view);
        return (host, presenter, view);
    }

    private static (TestHost Host, CustomerCreditPresenter Presenter, FakeCreditView View) CreditDialog(CustomerCreditDto? customer = null)
    {
        var host = new TestHost(Permissions.CustomerCreditManage);
        var credit = customer ?? Lan();
        host.CustomerDebts.Credits[credit.CustomerId] = credit;
        var presenter = host.Get<CustomerCreditPresenter>().For(credit);
        var view = new FakeCreditView();
        presenter.Attach(view);
        return (host, presenter, view);
    }

    [Fact]
    public async Task Collection_confirms_and_posts_with_the_debt_it_saw()
    {
        var (host, presenter, view) = Collection();
        using var _ = host;
        host.CustomerDebts.OnCollect = r => Paid(r, 350_000);
        presenter.CollectHalf();
        presenter.SetMethodIndex(1);
        presenter.SetReference(" FT2612 ");

        Assert.Null(await presenter.SaveAsync());

        var request = host.CustomerDebts.Collects.Single();
        Assert.Equal(175_000, request.Amount);
        Assert.Equal(PaymentMethod.BankTransfer, request.Method);
        Assert.Equal("FT2612", request.Reference);
        Assert.Equal(350_000, request.ExpectedDebt);
        Assert.StartsWith("Lập phiếu thu 175.000 ₫ (chuyển khoản) – Chị Lan trả nợ?", view.Questions.Single(), StringComparison.Ordinal);
        Assert.Equal("PT261214-0007", presenter.Payment!.Code);
    }

    [Fact]
    public async Task Collection_amount_over_the_debt_marks_the_field()
    {
        var (host, presenter, view) = Collection();
        using var _ = host;
        view.TypedAmount = 400_000;

        Assert.Equal(string.Empty, await presenter.SaveAsync());

        Assert.Equal("Không được vượt quá công nợ 350.000 ₫.", view.AmountErrors.Single());
        Assert.Empty(host.CustomerDebts.Collects);
    }

    [Fact]
    public async Task Collection_follows_a_debt_that_rose_meanwhile_and_asks_to_review()
    {
        var (host, presenter, view) = Collection();
        using var _ = host;
        host.CustomerDebts.SetDebt(1, 420_000);

        var banner = await presenter.SaveAsync();

        Assert.Equal(CustomerDebtErrors.DebtChanged(350_000, 420_000).Message, banner);
        Assert.Equal(420_000, presenter.Draft.Amount); // "thu hết" stays "thu hết"
        Assert.True(presenter.DebtRefreshed);
        Assert.Equal(1, view.Renders);
        Assert.Empty(view.Questions);
        Assert.Empty(host.CustomerDebts.Collects);
    }

    [Fact]
    public async Task Collection_refused_by_the_service_for_a_changed_debt_refreshes_the_dialog()
    {
        var (host, presenter, _) = Collection();
        using var __ = host;
        host.CustomerDebts.OnCollect = _ =>
        {
            host.CustomerDebts.SetDebt(1, 0);
            return Result.Failure<CustomerPaymentDto>(CustomerDebtErrors.DebtChanged(350_000, 0));
        };

        var banner = await presenter.SaveAsync();

        Assert.Equal("Chị Lan không còn nợ (có thể vừa trả ở máy khác). Đóng cửa sổ này và xem lại danh sách công nợ.", banner);
        Assert.Null(presenter.Payment);
    }

    [Fact]
    public async Task Collection_without_an_open_shift_shows_the_service_message()
    {
        var (host, presenter, _) = Collection();
        using var __ = host;
        host.CustomerDebts.OnCollect = _ => Result.Failure<CustomerPaymentDto>(CustomerDebtErrors.NoOpenShiftForCash);

        Assert.Equal(CustomerDebtErrors.NoOpenShiftForCash.Message, await presenter.SaveAsync());
    }

    [Fact]
    public async Task Credit_dialog_without_changes_says_so()
    {
        var (host, presenter, view) = CreditDialog();
        using var _ = host;

        var banner = await presenter.SaveAsync();

        Assert.StartsWith("Chưa có thay đổi nào", banner, StringComparison.Ordinal);
        Assert.Equal(1, view.Commits);
        Assert.Empty(host.CustomerDebts.Calls);
    }

    [Fact]
    public async Task Credit_dialog_saves_the_limit_only()
    {
        var (host, presenter, view) = CreditDialog();
        using var _ = host;
        presenter.SetLimit(2_000_000);

        Assert.Null(await presenter.SaveAsync());

        Assert.Equal(new[] { "limit:1:2000000" }, host.CustomerDebts.Calls);
        Assert.StartsWith("Hạn mức ghi nợ của Chị Lan: 1.000.000 ₫ → 2.000.000 ₫.", view.Questions.Single(), StringComparison.Ordinal);
        Assert.Equal(1_650_000, presenter.Saved!.AvailableCredit);
    }

    [Fact]
    public async Task Credit_dialog_requires_a_reason_and_an_amount_to_adjust()
    {
        var (host, presenter, view) = CreditDialog();
        using var _ = host;
        presenter.SetModeIndex(1);

        Assert.Equal(string.Empty, await presenter.SaveAsync());

        Assert.Equal("Nhập số tiền điều chỉnh lớn hơn 0.", view.FieldErrors[CustomerCreditPresenter.AmountField]);
        Assert.Equal("Vui lòng nhập lý do điều chỉnh công nợ.", view.FieldErrors[CustomerCreditPresenter.ReasonField]);
        Assert.Empty(host.CustomerDebts.Calls);

        presenter.SetModeIndex(0); // back to "không điều chỉnh" clears the marks
        Assert.Null(view.FieldErrors[CustomerCreditPresenter.AmountField]);
        Assert.Null(view.FieldErrors[CustomerCreditPresenter.ReasonField]);
    }

    [Theory]
    [InlineData(1, 120_000, "adjust:1:120000:Nợ cũ chuyển từ sổ tay", 470_000)]
    [InlineData(2, 50_000, "adjust:1:-50000:Nợ cũ chuyển từ sổ tay", 300_000)]
    public async Task Credit_dialog_records_nợ_cũ_or_a_correction(int mode, decimal amount, string call, decimal debtAfter)
    {
        var (host, presenter, _) = CreditDialog();
        using var __ = host;
        presenter.SetModeIndex(mode);
        presenter.SetAdjustAmount(amount);
        presenter.SetReason("Nợ cũ chuyển từ sổ tay");

        Assert.Null(await presenter.SaveAsync());

        Assert.Equal(new[] { call }, host.CustomerDebts.Calls);
        Assert.Equal(debtAfter, presenter.Saved!.DebtBalance);
    }

    [Fact]
    public async Task Credit_dialog_keeps_a_saved_limit_when_the_adjustment_fails_and_retries_only_the_adjustment()
    {
        var (host, presenter, _) = CreditDialog();
        using var __ = host;
        presenter.SetLimit(800_000);
        presenter.SetModeIndex(2);
        presenter.SetAdjustAmount(100_000);
        presenter.SetReason("Ghi nhầm công nợ");
        host.CustomerDebts.FailAdjustWith = Error.Conflict("Công nợ vừa thay đổi.");

        var banner = await presenter.SaveAsync();

        Assert.Equal("Đã lưu hạn mức nhưng chưa điều chỉnh được công nợ: Công nợ vừa thay đổi.", banner);
        Assert.Equal(800_000, presenter.Saved!.CreditLimit);

        host.CustomerDebts.FailAdjustWith = null;
        Assert.Null(await presenter.SaveAsync());
        Assert.Equal(new[] { "limit:1:800000", "adjust:1:-100000:Ghi nhầm công nợ", "adjust:1:-100000:Ghi nhầm công nợ" }, host.CustomerDebts.Calls);
        Assert.Equal(250_000, presenter.Saved!.DebtBalance);
    }

    [Fact]
    public async Task Credit_dialog_stops_when_the_user_reviews_again()
    {
        var (host, presenter, view) = CreditDialog();
        using var _ = host;
        presenter.SetLimit(0);
        view.ConfirmAnswer = false;

        Assert.Equal(string.Empty, await presenter.SaveAsync());

        Assert.StartsWith("Tắt bán ghi nợ cho Chị Lan", view.Questions.Single(), StringComparison.Ordinal);
        Assert.Empty(host.CustomerDebts.Calls);
    }
}
