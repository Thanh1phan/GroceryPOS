using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Partners;
using GroceryPOS.Application.Sales;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Sales;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Purchasing;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Presentation.Partners;

/// <summary>The Công nợ KH screen as seen by its presenter.</summary>
public interface ICustomerDebtView : IView
{
    void ShowReceivables(IReadOnlyList<CustomerReceivableRow> rows);

    void ShowPayments(IReadOnlyList<CustomerPaymentRow> rows);

    void ShowSummary(CustomerDebtSummary summary);

    /// <summary>Marks the "Từ" date as invalid (or clears it with null).</summary>
    void ShowPeriodError(string? message);

    /// <summary>Opens the collection dialog; the posted phiếu thu, or null when cancelled.</summary>
    CustomerPaymentDto? OpenCollection(CustomerCreditDto customer);

    /// <summary>Opens the "Hạn mức &amp; công nợ" dialog; the new credit position, or null when nothing was saved.</summary>
    CustomerCreditDto? OpenCredit(CustomerCreditDto customer);

    /// <summary>Opens the debt ledger (sổ công nợ) of one customer.</summary>
    void OpenLedger(int customerId);

    /// <summary>Asks for a reason (one-click <paramref name="suggestions"/>, required); null when the user backed out.</summary>
    string? AskReason(string title, string message, IReadOnlyList<string> suggestions);
}

/// <summary>
/// Công nợ KH screen logic: customers who owe the store (as of now), the collections of a period with "latest wins"
/// loading, the KPI cards, Thu nợ (re-reads the debt first), Sổ công nợ, Hạn mức &amp; công nợ and Hủy phiếu thu with a
/// reason. Collecting needs <c>customers.collect</c>; limits, adjustments and cancelling need <c>customers.credit</c>.
/// </summary>
public sealed class CustomerDebtPresenter : Presenter<ICustomerDebtView>
{
    public const string Title = "Công nợ khách hàng";

    /// <summary>One-click reasons offered when cancelling a collection.</summary>
    public static readonly IReadOnlyList<string> CancelReasons = ["Lập nhầm phiếu", "Sai số tiền", "Nhầm khách hàng"];

    private DocumentPeriod _period = DocumentPeriod.ThisMonth(DateTime.Today);
    private IReadOnlyList<CustomerReceivableRow>? _receivables;
    private IReadOnlyList<CustomerPaymentRow>? _payments;
    private long _loadVersion;

    public CustomerDebtPresenter(IServiceScopeFactory scopeFactory, ICurrentUser currentUser)
        : base(scopeFactory)
    {
        ArgumentNullException.ThrowIfNull(currentUser);
        CanCollect = currentUser.HasPermission(Permissions.CustomerDebtCollect);
        CanManageCredit = currentUser.HasPermission(Permissions.CustomerCreditManage);
    }

    /// <summary>Thu nợ needs <c>customers.collect</c>.</summary>
    public bool CanCollect { get; }

    /// <summary>Hạn mức, điều chỉnh and Hủy phiếu thu need <c>customers.credit</c>.</summary>
    public bool CanManageCredit { get; }

    public DocumentPeriod Period => _period;

    public IReadOnlyList<CustomerReceivableRow> Receivables => _receivables ?? [];

    public CustomerDebtSummary Summary => new(_receivables, _payments);

    /// <summary>Thu nợ is offered only for a customer who still owes.</summary>
    public bool CanCollectFrom(int? customerId) => CanCollect && customerId is { } id && Receivables.Any(r => r.CustomerId == id);

    public bool CanCancel(CustomerPaymentRow? row) => CanManageCredit && row is { IsCancelled: false };

    /// <summary>Reloads the receivables and then the collections of <paramref name="period"/>.</summary>
    public Task LoadAsync(DocumentPeriod? period = null) => LoadCoreAsync(period ?? _period, withReceivables: true);

    /// <summary>Reloads the collections only (the period changed).</summary>
    public Task FilterAsync(DocumentPeriod period) => LoadCoreAsync(period, withReceivables: false);

    private async Task LoadCoreAsync(DocumentPeriod period, bool withReceivables)
    {
        ArgumentNullException.ThrowIfNull(period);
        _period = period;
        var from = (period.From ?? DateTime.Today.AddDays(-30)).Date;
        var to = (period.To ?? DateTime.Today).Date.AddDays(1);
        var validPeriod = from < to;
        var version = ++_loadVersion;
        View.ShowPeriodError(validPeriod ? null : "Từ ngày phải trước đến ngày.");
        if (!validPeriod && !withReceivables)
        {
            return;
        }

        var loaded = await UseScopeAsync(async sp =>
        {
            var offset = StoreOffset(sp);
            var debts = sp.GetRequiredService<ICustomerDebtService>();
            var receivables = withReceivables ? await debts.ListReceivablesAsync() : null;
            var paid = validPeriod
                ? await debts.SearchPaymentsAsync(new CustomerDebtFilter(StoreCalendar.StartOf(from, offset), StoreCalendar.StartOf(to, offset)))
                : null;
            return (offset, receivables, paid);
        });
        if (version != _loadVersion || !ViewAlive)
        {
            return;
        }

        if (loaded.receivables is { } receivables)
        {
            if (receivables.IsSuccess)
            {
                _receivables = receivables.Value.Items.Select(r => CustomerReceivableRow.From(r, loaded.offset)).ToList();
                View.ShowReceivables(_receivables);
            }
            else
            {
                View.ToastError($"Không tải được công nợ khách hàng: {receivables.Error.Message}", Title);
            }
        }

        if (loaded.paid is { } paid)
        {
            if (paid.IsSuccess)
            {
                _payments = paid.Value.Select(p => CustomerPaymentRow.From(p, loaded.offset)).ToList();
                View.ShowPayments(_payments);
            }
            else
            {
                _payments = null;
                View.ToastError($"Không tải được phiếu thu nợ: {paid.Error.Message}", Title);
            }
        }

        View.ShowSummary(Summary);
    }

    /// <summary>
    /// Thu nợ (F6): re-reads the customer's debt (a sale on account at the till may have changed it), opens the
    /// collection dialog with the fresh balance, confirms with a toast and reloads.
    /// </summary>
    public async Task CollectAsync(int? customerId)
    {
        if (customerId is not { } id)
        {
            return;
        }

        if (!CanCollect)
        {
            View.ShowWarning(CustomerDebtErrors.CollectForbidden.Message, Title);
            return;
        }

        var fresh = await UseAsync<ICustomerDebtService, Result<CustomerCreditDto>>(s => s.GetCreditAsync(id));
        if (!ViewAlive)
        {
            return;
        }

        if (fresh.IsFailure)
        {
            View.ShowWarning(fresh.Error.Message, Title);
            return;
        }

        if (fresh.Value.DebtBalance <= 0)
        {
            View.ShowInfo($"{fresh.Value.Name} không còn nợ (có thể vừa trả ở máy khác).", Title);
            await LoadAsync();
            return;
        }

        if (View.OpenCollection(fresh.Value) is not { } payment)
        {
            if (Receivables.FirstOrDefault(r => r.CustomerId == id)?.DebtBalance != fresh.Value.DebtBalance)
            {
                await LoadAsync(); // the list showed a stale balance
            }

            return;
        }

        View.ToastSuccess(
            payment.DebtAfter <= 0
                ? $"Phiếu thu {payment.Code}: {Vnd.Format(payment.Amount)} ({payment.MethodName}). {payment.CustomerName} đã hết nợ."
                : $"Phiếu thu {payment.Code}: {Vnd.Format(payment.Amount)} ({payment.MethodName}). {payment.CustomerName} còn nợ {Vnd.Format(payment.DebtAfter)}.",
            "Đã thu nợ khách hàng");
        if (ViewAlive)
        {
            await LoadAsync();
        }
    }

    /// <summary>Hạn mức &amp; công nợ (F8): re-reads the customer's credit, opens the dialog, confirms and reloads.</summary>
    public async Task EditCreditAsync(int? customerId)
    {
        if (customerId is not { } id)
        {
            return;
        }

        if (!CanManageCredit)
        {
            View.ShowWarning(CustomerDebtErrors.CreditForbidden.Message, Title);
            return;
        }

        var fresh = await UseAsync<ICustomerDebtService, Result<CustomerCreditDto>>(s => s.GetCreditAsync(id));
        if (!ViewAlive)
        {
            return;
        }

        if (fresh.IsFailure)
        {
            View.ShowWarning(fresh.Error.Message, Title);
            return;
        }

        if (View.OpenCredit(fresh.Value) is not { } saved)
        {
            return;
        }

        View.ToastSuccess(CreditToast(saved), "Đã lưu hạn mức & công nợ");
        if (ViewAlive)
        {
            await LoadAsync();
        }
    }

    /// <summary>"Hạn mức 2.000.000 ₫ · đang nợ 500.000 ₫." – the toast after the credit dialog saved.</summary>
    public static string CreditToast(CustomerCreditDto saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        return saved.AllowsCredit
            ? $"{saved.Name}: hạn mức {Vnd.Format(saved.CreditLimit)} · đang nợ {Vnd.Format(saved.DebtBalance)} · còn được nợ {Vnd.Format(saved.AvailableCredit)}."
            : $"{saved.Name}: không mua ghi nợ · đang nợ {Vnd.Format(saved.DebtBalance)}.";
    }

    /// <summary>Sổ công nợ (F7).</summary>
    public void ShowLedger(int? customerId)
    {
        if (customerId is { } id)
        {
            View.OpenLedger(id);
        }
    }

    /// <summary>Hủy phiếu thu: asks for a reason, cancels (the debt comes back), confirms and reloads.</summary>
    public async Task CancelPaymentAsync(CustomerPaymentRow? row)
    {
        if (row is not { IsCancelled: false })
        {
            return;
        }

        if (!CanManageCredit)
        {
            View.ShowWarning(CustomerDebtErrors.CreditForbidden.Message, Title);
            return;
        }

        var cash = row.MethodName == SaleLabels.Of(PaymentMethod.Cash) ? " Nếu ca thu tiền còn mở, số tiền sẽ được chi ra khỏi két." : string.Empty;
        var reason = View.AskReason(
            "Hủy phiếu thu nợ",
            $"Hủy phiếu thu {row.Code} ({row.CustomerName}, {Vnd.Format(row.Amount)})? Công nợ của khách sẽ tăng lại {Vnd.Format(row.Amount)}.{cash}",
            CancelReasons);
        if (FormInput.Optional(reason) is not { } trimmed)
        {
            return;
        }

        var result = await UseAsync<ICustomerDebtService, Result<CustomerPaymentDto>>(s => s.CancelPaymentAsync(row.Id, trimmed));
        if (!ViewAlive)
        {
            return;
        }

        if (result.IsFailure)
        {
            View.ShowWarning(result.Error.Message, "Hủy phiếu thu nợ");
            await LoadAsync();
            return;
        }

        View.ToastSuccess($"Đã hủy phiếu thu {row.Code}. Công nợ của {row.CustomerName} tăng lại {Vnd.Format(row.Amount)}.", Title);
        await LoadAsync();
    }

    private static TimeSpan StoreOffset(IServiceProvider services) =>
        (services.GetService<SalesOptions>() ?? SalesOptions.Default).StoreUtcOffset;
}
