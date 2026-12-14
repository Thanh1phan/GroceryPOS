using GroceryPOS.Application.Common;
using GroceryPOS.Application.Partners;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Sales;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Partners;
using GroceryPOS.Presentation.Purchasing;

namespace GroceryPOS.Presentation.Tests;

public sealed class CustomerDebtPresenterTests
{
    private static readonly TimeSpan Vn = TimeSpan.FromHours(7);
    private static readonly DocumentPeriod December = new(new DateTime(2026, 12, 1), new DateTime(2026, 12, 14));

    private sealed class FakeCustomerDebtView : RecordingView, ICustomerDebtView
    {
        public List<IReadOnlyList<CustomerReceivableRow>> ReceivablesShown { get; } = new();
        public List<IReadOnlyList<CustomerPaymentRow>> PaymentsShown { get; } = new();
        public CustomerDebtSummary? SummaryShown { get; private set; }
        public List<string?> PeriodErrors { get; } = new();
        public List<CustomerCreditDto> CollectionDialogs { get; } = new();
        public CustomerPaymentDto? CollectionResult { get; set; }
        public List<CustomerCreditDto> CreditDialogs { get; } = new();
        public CustomerCreditDto? CreditResult { get; set; }
        public List<int> LedgersOpened { get; } = new();
        public string? ReasonAnswer { get; set; } = "Lập nhầm phiếu";
        public List<string> ReasonQuestions { get; } = new();

        public void ShowReceivables(IReadOnlyList<CustomerReceivableRow> rows) => ReceivablesShown.Add(rows);

        public void ShowPayments(IReadOnlyList<CustomerPaymentRow> rows) => PaymentsShown.Add(rows);

        public void ShowSummary(CustomerDebtSummary summary) => SummaryShown = summary;

        public void ShowPeriodError(string? message) => PeriodErrors.Add(message);

        public CustomerPaymentDto? OpenCollection(CustomerCreditDto customer)
        {
            CollectionDialogs.Add(customer);
            return CollectionResult;
        }

        public CustomerCreditDto? OpenCredit(CustomerCreditDto customer)
        {
            CreditDialogs.Add(customer);
            return CreditResult;
        }

        public void OpenLedger(int customerId) => LedgersOpened.Add(customerId);

        public string? AskReason(string title, string message, IReadOnlyList<string> suggestions)
        {
            ReasonQuestions.Add(message);
            return ReasonAnswer;
        }
    }

    internal static CustomerCreditDto Credit(int id, string name, decimal limit, decimal debt) =>
        new(id, $"KH{id:000000}", name, "0901234567", limit, debt, Math.Max(0, limit - debt), true);

    private static CustomerPaymentDto Payment(int id, int customerId, DateTimeOffset paidAt, decimal amount, bool cancelled = false, PaymentMethod method = PaymentMethod.Cash) =>
        new(id, $"PT261205-{id:0000}", customerId, customerId == 1 ? "Chị Lan" : "Anh Tư", amount, method, SaleLabels.Of(method),
            paidAt, null, null, amount + 50_000, 50_000, ShiftId: 1, cancelled, cancelled ? paidAt.AddHours(1) : null, cancelled ? "Sai số tiền" : null);

    private static (TestHost Host, CustomerDebtPresenter Presenter, FakeCustomerDebtView View) Create(params string[] permissions)
    {
        var host = new TestHost(permissions.Length == 0 ? [Permissions.CustomerDebtCollect, Permissions.CustomerCreditManage] : permissions);
        host.CustomerDebts.Credits[1] = Credit(1, "Chị Lan", 1_000_000, 350_000);
        host.CustomerDebts.Credits[2] = Credit(2, "Anh Tư", 500_000, 650_000); // over the limit
        host.CustomerDebts.Credits[3] = Credit(3, "Cô Ba", 2_000_000, 0);
        host.CustomerDebts.Payments.AddRange(new[]
        {
            Payment(1, 1, new DateTimeOffset(2026, 12, 5, 9, 0, 0, Vn), 200_000),
            Payment(2, 2, new DateTimeOffset(2026, 12, 6, 14, 30, 0, Vn), 100_000, cancelled: true),
            Payment(3, 2, new DateTimeOffset(2026, 12, 14, 23, 59, 0, Vn), 50_000, method: PaymentMethod.BankTransfer),
            Payment(4, 1, new DateTimeOffset(2026, 11, 30, 23, 0, 0, Vn), 999_000), // outside the period
        });
        var presenter = host.Get<CustomerDebtPresenter>();
        var view = new FakeCustomerDebtView();
        presenter.Attach(view);
        return (host, presenter, view);
    }

    [Fact]
    public void Permissions_split_collecting_from_credit_management()
    {
        using var cashier = new TestHost(Permissions.CustomerDebtCollect);
        using var manager = new TestHost(Permissions.CustomerCreditManage);
        Assert.True(cashier.Get<CustomerDebtPresenter>().CanCollect);
        Assert.False(cashier.Get<CustomerDebtPresenter>().CanManageCredit);
        Assert.False(manager.Get<CustomerDebtPresenter>().CanCollect);
        Assert.True(manager.Get<CustomerDebtPresenter>().CanManageCredit);
    }

    [Fact]
    public async Task Load_shows_receivables_collections_in_store_time_and_the_summary()
    {
        var (host, presenter, view) = Create();
        using var _ = host;

        await presenter.LoadAsync(December);

        var receivables = view.ReceivablesShown.Single();
        Assert.Equal(new[] { 2, 1 }, receivables.Select(r => r.CustomerId));
        Assert.True(receivables[0].IsOverLimit);
        Assert.Equal("Vượt hạn mức 150.000 ₫", receivables[0].StatusText);
        Assert.Equal(Tone.Danger, receivables[0].StatusTone);
        Assert.Equal("Còn được nợ 650.000 ₫", receivables[1].StatusText);

        var payments = view.PaymentsShown.Single();
        Assert.Equal(new[] { 1, 2, 3 }, payments.Select(p => p.Id));
        Assert.Equal(new DateTime(2026, 12, 6, 14, 30, 0), payments[1].PaidAt);
        Assert.Equal("Đã hủy: Sai số tiền", payments[1].StatusName);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, Vn), host.CustomerDebts.Searches.Single().From);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 0, 0, 0, Vn), host.CustomerDebts.Searches.Single().To);

        var summary = view.SummaryShown!;
        Assert.Equal("1.000.000 ₫", summary.TotalText);
        Assert.Equal("2 khách đang nợ", summary.TotalNote);
        Assert.Equal("250.000 ₫", summary.CollectedText);
        Assert.Equal("2 phiếu thu · 1 phiếu đã hủy", summary.CollectedNote);
        Assert.Equal("1", summary.OverLimitText);
        Assert.Equal("vượt tổng 150.000 ₫", summary.OverLimitNote);
        Assert.Equal(Tone.Danger, summary.OverLimitTone);
        Assert.Equal("650.000 ₫", summary.LargestText);
        Assert.Equal("Anh Tư", summary.LargestNote);
    }

    [Fact]
    public void Summary_shows_dashes_with_a_reason_when_nothing_loaded()
    {
        var empty = CustomerDebtSummary.Empty;
        Assert.Equal("–", empty.TotalText);
        Assert.Equal("Không tải được công nợ", empty.TotalNote);
        Assert.Equal("–", empty.CollectedText);
        Assert.Equal("Không tải được phiếu thu", empty.CollectedNote);
        Assert.Equal("–", empty.OverLimitText);
        Assert.Equal(Tone.Normal, empty.OverLimitTone);
        Assert.Equal("–", empty.LargestText);
    }

    [Fact]
    public async Task Reversed_period_marks_the_date_and_skips_the_search()
    {
        var (host, presenter, view) = Create();
        using var _ = host;

        await presenter.FilterAsync(new DocumentPeriod(new DateTime(2026, 12, 10), new DateTime(2026, 12, 1)));

        Assert.Equal("Từ ngày phải trước đến ngày.", view.PeriodErrors.Single());
        Assert.Empty(host.CustomerDebts.Searches);
        Assert.Empty(view.PaymentsShown);
    }

    [Fact]
    public async Task Load_errors_are_toasted_and_the_card_says_why()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        host.CustomerDebts.FailReceivablesWith = CustomerDebtErrors.ViewForbidden;
        host.CustomerDebts.FailSearchWith = CustomerDebtErrors.ViewForbidden;

        await presenter.LoadAsync(December);

        Assert.Equal(2, view.Errors.Count);
        Assert.Contains(view.Errors, e => e.StartsWith("Không tải được công nợ khách hàng", StringComparison.Ordinal));
        Assert.Equal("Không tải được phiếu thu", view.SummaryShown!.CollectedNote);
    }

    [Fact]
    public async Task An_older_period_load_never_overwrites_a_newer_one()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        var gate = new TaskCompletionSource();
        host.CustomerDebts.BeforeSearchReturns = () => gate.Task;
        var slow = presenter.FilterAsync(December);

        host.CustomerDebts.BeforeSearchReturns = null;
        await presenter.FilterAsync(new DocumentPeriod(new DateTime(2026, 11, 1), new DateTime(2026, 11, 30)));
        gate.SetResult();
        await slow;

        Assert.Equal(new[] { 4 }, view.PaymentsShown.Single().Select(p => p.Id));
    }

    [Fact]
    public async Task Collect_is_offered_only_for_customers_who_owe()
    {
        var (host, presenter, _) = Create();
        using var __ = host;
        await presenter.LoadAsync(December);

        Assert.True(presenter.CanCollectFrom(1));
        Assert.False(presenter.CanCollectFrom(3));
        Assert.False(presenter.CanCollectFrom(null));
    }

    [Fact]
    public async Task Collect_rereads_the_debt_opens_the_dialog_toasts_and_reloads()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        await presenter.LoadAsync(December);
        host.CustomerDebts.SetDebt(1, 400_000); // a sale on account at the till meanwhile
        view.CollectionResult = Payment(9, 1, DateTimeOffset.Now, 400_000) with { DebtAfter = 0 };

        await presenter.CollectAsync(1);

        Assert.Equal(400_000, view.CollectionDialogs.Single().DebtBalance);
        Assert.Equal("Phiếu thu PT261205-0009: 400.000 ₫ (Tiền mặt). Chị Lan đã hết nợ.", view.Successes.Single());
        Assert.Equal(2, view.ReceivablesShown.Count);
    }

    [Fact]
    public async Task Collect_from_a_customer_who_paid_elsewhere_says_so_without_a_dialog()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        await presenter.LoadAsync(December);
        host.CustomerDebts.SetDebt(1, 0);

        await presenter.CollectAsync(1);

        Assert.Empty(view.CollectionDialogs);
        Assert.Equal("Chị Lan không còn nợ (có thể vừa trả ở máy khác).", view.Infos.Single());
        Assert.Equal(2, view.ReceivablesShown.Count);
    }

    [Fact]
    public async Task Collect_without_permission_warns()
    {
        var (host, presenter, view) = Create(Permissions.CustomerCreditManage);
        using var _ = host;

        await presenter.CollectAsync(1);

        Assert.Equal(CustomerDebtErrors.CollectForbidden.Message, view.Warnings.Single());
        Assert.Empty(host.CustomerDebts.Calls);
    }

    [Fact]
    public async Task Cancel_asks_for_a_reason_mentions_the_drawer_for_cash_and_reloads()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        await presenter.LoadAsync(December);
        var row = view.PaymentsShown.Single()[0];

        await presenter.CancelPaymentAsync(row);

        Assert.Contains("chi ra khỏi két", view.ReasonQuestions.Single(), StringComparison.Ordinal);
        Assert.Contains("cancel:1:Lập nhầm phiếu", host.CustomerDebts.Calls);
        Assert.Equal("Đã hủy phiếu thu PT261205-0001. Công nợ của Chị Lan tăng lại 200.000 ₫.", view.Successes.Single());
        Assert.Equal(2, view.ReceivablesShown.Count);
    }

    [Fact]
    public async Task Cancel_a_transfer_backing_out_or_an_already_cancelled_row_changes_nothing()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        await presenter.LoadAsync(December);
        var rows = view.PaymentsShown.Single();
        view.ReasonAnswer = null;

        await presenter.CancelPaymentAsync(rows[2]);
        await presenter.CancelPaymentAsync(rows[1]);

        Assert.DoesNotContain("két", view.ReasonQuestions.Single(), StringComparison.Ordinal);
        Assert.DoesNotContain(host.CustomerDebts.Calls, c => c.StartsWith("cancel", StringComparison.Ordinal));
        Assert.False(presenter.CanCancel(rows[1]));
        Assert.True(presenter.CanCancel(rows[0]));
    }

    [Fact]
    public async Task Cancelling_needs_credit_permission()
    {
        var (host, presenter, view) = Create(Permissions.CustomerDebtCollect);
        using var _ = host;
        await presenter.LoadAsync(December);

        await presenter.CancelPaymentAsync(view.PaymentsShown.Single()[0]);

        Assert.False(presenter.CanCancel(view.PaymentsShown.Single()[0]));
        Assert.Equal(CustomerDebtErrors.CreditForbidden.Message, view.Warnings.Single());
        Assert.Empty(view.ReasonQuestions);
    }

    [Fact]
    public async Task Edit_credit_opens_with_the_fresh_position_and_toasts_the_result()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        view.CreditResult = Credit(3, "Cô Ba", 3_000_000, 200_000);

        await presenter.EditCreditAsync(3);

        Assert.Equal(2_000_000, view.CreditDialogs.Single().CreditLimit);
        Assert.Equal("Cô Ba: hạn mức 3.000.000 ₫ · đang nợ 200.000 ₫ · còn được nợ 2.800.000 ₫.", view.Successes.Single());
        Assert.Single(view.ReceivablesShown);
    }

    [Fact]
    public void Credit_toast_for_a_customer_without_credit()
    {
        Assert.Equal("Cô Ba: không mua ghi nợ · đang nợ 0 ₫.", CustomerDebtPresenter.CreditToast(Credit(3, "Cô Ba", 0, 0)));
    }

    [Fact]
    public void Ledger_opens_for_the_selected_customer_only()
    {
        var (host, presenter, view) = Create();
        using var _ = host;

        presenter.ShowLedger(null);
        presenter.ShowLedger(2);

        Assert.Equal(new[] { 2 }, view.LedgersOpened);
    }
}
