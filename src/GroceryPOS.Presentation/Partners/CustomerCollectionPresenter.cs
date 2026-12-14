using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Partners;
using GroceryPOS.Domain.Sales;
using GroceryPOS.Presentation.Mvp;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Presentation.Partners;

/// <summary>The Thu nợ khách hàng (phiếu thu) dialog as seen by its presenter.</summary>
public interface ICustomerCollectionView : IView
{
    /// <summary>Commits a half-typed amount and returns it.</summary>
    decimal CommitAmount();

    /// <summary>Marks the amount box invalid and focuses it.</summary>
    void ShowAmountError(string message);

    /// <summary>Redraws the debt line, amount (and its maximum), the "Thu một nửa" chip and the remaining-debt line.</summary>
    void Render();
}

/// <summary>
/// Thu nợ khách hàng logic over <see cref="CustomerCollectionDraft"/>: amount with "Thu hết" / "Thu một nửa", cash or
/// transfer, the live remaining-debt line and the save call. The debt is re-read before the confirmation (a sale on
/// account at the till may have raised it meanwhile); the service double-checks through
/// <see cref="CustomerPaymentRequest.ExpectedDebt"/>.
/// </summary>
public sealed class CustomerCollectionPresenter : Presenter<ICustomerCollectionView>
{
    public static readonly IReadOnlyList<PaymentMethod> Methods = [PaymentMethod.Cash, PaymentMethod.BankTransfer];

    public static readonly IReadOnlyList<string> MethodNames = ["Tiền mặt", "Chuyển khoản"];

    private CustomerCollectionDraft? _draft;

    public CustomerCollectionPresenter(IServiceScopeFactory scopeFactory)
        : base(scopeFactory)
    {
    }

    public CustomerCollectionDraft Draft => _draft ?? throw new InvalidOperationException("Call For(customer) before using the presenter.");

    public string Title => $"Thu nợ – {Draft.Customer.Name}";

    public string HeaderLine => string.IsNullOrWhiteSpace(Draft.Customer.Phone)
        ? $"{Draft.Customer.Code} – {Draft.Customer.Name}"
        : $"{Draft.Customer.Code} – {Draft.Customer.Name} · {Draft.Customer.Phone}";

    public string DebtLine => $"Khách đang nợ: {Vnd.Format(Draft.Debt)}";

    public decimal MaxAmount => Math.Max(0, Draft.Debt);

    public string HalfChipText => $"Thu một nửa ({Vnd.Format(Draft.HalfAmount)})";

    public int MethodIndex => Methods.ToList().IndexOf(Draft.Method);

    /// <summary>"Khách còn nợ …": red when the amount is more than the debt, green when it settles it.</summary>
    public (string Text, Tone Tone) After =>
        (Draft.AfterText, Draft.DebtAfter < 0 ? Tone.Danger : Draft.DebtAfter == 0 ? Tone.Success : Tone.Normal);

    /// <summary>The phiếu thu, once <see cref="SaveAsync"/> succeeded.</summary>
    public CustomerPaymentDto? Payment { get; private set; }

    /// <summary>True when the dialog showed a newer debt than the one it was opened with.</summary>
    public bool DebtRefreshed { get; private set; }

    public CustomerCollectionPresenter For(CustomerCreditDto customer)
    {
        ArgumentNullException.ThrowIfNull(customer);
        _draft = new CustomerCollectionDraft(customer);
        Payment = null;
        DebtRefreshed = false;
        return this;
    }

    public void SetAmount(decimal amount) => Draft.SetAmount(amount);

    public void SetMethodIndex(int index) => Draft.SetMethod(Methods[Math.Clamp(index, 0, Methods.Count - 1)]);

    public void CollectAll() => Draft.CollectAll();

    public void CollectHalf() => Draft.CollectHalf();

    public void SetReference(string? reference) => Draft.SetReference(reference);

    public void SetNote(string? note) => Draft.SetNote(note);

    /// <summary>Records the collection; the banner message, empty when a field shows the problem, or null when saved.</summary>
    public async Task<string?> SaveAsync()
    {
        Draft.SetAmount(View.CommitAmount());
        if (Draft.Blocker is { } blocker)
        {
            View.ShowAmountError(blocker);
            return string.Empty;
        }

        if (await RefreshDebtAsync() is { } changed)
        {
            return changed;
        }

        if (Draft.Blocker is { } stillBlocked)
        {
            View.ShowAmountError(stillBlocked);
            return string.Empty;
        }

        if (!View.Confirm(Draft.ConfirmText, "Thu nợ khách hàng", "Lập phiếu thu"))
        {
            return string.Empty;
        }

        var request = Draft.BuildRequest();
        if (request.IsFailure)
        {
            return request.Error.Message;
        }

        var result = await UseAsync<ICustomerDebtService, Result<CustomerPaymentDto>>(s => s.CollectAsync(request.Value));
        if (result.IsSuccess)
        {
            Payment = result.Value;
            return null;
        }

        if (result.Error.Code == CustomerDebtErrors.DebtChangedCode || result.Error == CustomerDebtErrors.NoDebt)
        {
            return await RefreshDebtAsync() ?? result.Error.Message;
        }

        return result.Error.Message;
    }

    /// <summary>
    /// Re-reads the customer's debt. Null when it is unchanged (or could not be read – the service still checks);
    /// otherwise the draft and view are updated and the banner text is returned.
    /// </summary>
    private async Task<string?> RefreshDebtAsync()
    {
        var credit = await UseAsync<ICustomerDebtService, Result<CustomerCreditDto>>(s => s.GetCreditAsync(Draft.Customer.CustomerId));
        if (credit.IsFailure || !ViewAlive)
        {
            return null;
        }

        var seen = Draft.Debt;
        if (!Draft.RefreshDebt(credit.Value))
        {
            return null;
        }

        DebtRefreshed = true;
        View.Render();
        return credit.Value.DebtBalance <= 0
            ? $"{credit.Value.Name} không còn nợ (có thể vừa trả ở máy khác). Đóng cửa sổ này và xem lại danh sách công nợ."
            : CustomerDebtErrors.DebtChanged(seen, credit.Value.DebtBalance).Message;
    }
}
