using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Purchasing;
using GroceryPOS.Domain.Sales;
using GroceryPOS.Presentation.Mvp;

namespace GroceryPOS.Presentation.Purchasing;

/// <summary>The Trả nợ nhà cung cấp (phiếu chi) dialog as seen by its presenter.</summary>
public interface ISupplierPaymentView : IView
{
    /// <summary>Commits a half-typed amount and returns it.</summary>
    decimal CommitAmount();

    /// <summary>Marks the amount box invalid and focuses it.</summary>
    void ShowAmountError(string message);

    /// <summary>Redraws the debt line, amount (and its maximum), the "Trả một nửa" chip and the remaining-debt line.</summary>
    void Render();
}

/// <summary>
/// Trả nợ nhà cung cấp logic over <see cref="SupplierPaymentDraft"/>: amount with "Trả hết" / "Trả một nửa", cash or
/// transfer, the live remaining-debt line and the save call. The dialog can stay open while another machine records
/// a receipt on credit, a payment or a supplier return, so the debt is re-read before the confirmation: a changed debt
/// is shown (a "trả hết" amount follows it) and the user reviews it before paying. The service double-checks through
/// <see cref="SupplierPaymentRequest.ExpectedDebt"/>, so a change in the last second is caught too.
/// </summary>
public sealed class SupplierPaymentPresenter : Presenter<ISupplierPaymentView>
{
    public static readonly IReadOnlyList<PaymentMethod> Methods = [PaymentMethod.Cash, PaymentMethod.BankTransfer];

    public static readonly IReadOnlyList<string> MethodNames = ["Tiền mặt", "Chuyển khoản"];

    private SupplierPaymentDraft? _draft;

    public SupplierPaymentPresenter(Microsoft.Extensions.DependencyInjection.IServiceScopeFactory scopeFactory)
        : base(scopeFactory)
    {
    }

    public SupplierPaymentDraft Draft => _draft ?? throw new InvalidOperationException("Call For(supplier) before using the presenter.");

    public string Title => $"Trả nợ nhà cung cấp – {Draft.Supplier.Name}";

    public string HeaderLine => $"{Draft.Supplier.Code} – {Draft.Supplier.Name}";

    public string DebtLine => $"Công nợ hiện tại: {Vnd.Format(Draft.Debt)}";

    public decimal MaxAmount => Math.Max(0, Draft.Debt);

    public string HalfChipText => $"Trả một nửa ({Vnd.Format(Draft.HalfAmount)})";

    public int MethodIndex => Methods.ToList().IndexOf(Draft.Method);

    /// <summary>"Công nợ còn lại …": red when the amount is more than the debt, green when it settles it.</summary>
    public (string Text, Tone Tone) After =>
        (Draft.AfterText, Draft.DebtAfter < 0 ? Tone.Danger : Draft.DebtAfter == 0 ? Tone.Success : Tone.Normal);

    /// <summary>The phiếu chi, once <see cref="SaveAsync"/> succeeded.</summary>
    public SupplierPaymentDto? Payment { get; private set; }

    /// <summary>True when the dialog showed a newer debt than the one it was opened with (the list behind it is stale).</summary>
    public bool DebtRefreshed { get; private set; }

    public SupplierPaymentPresenter For(SupplierPayableDto supplier)
    {
        ArgumentNullException.ThrowIfNull(supplier);
        _draft = new SupplierPaymentDraft(supplier);
        Payment = null;
        DebtRefreshed = false;
        return this;
    }

    public void SetAmount(decimal amount) => Draft.SetAmount(amount);

    public void SetMethodIndex(int index) => Draft.SetMethod(Methods[Math.Clamp(index, 0, Methods.Count - 1)]);

    public void PayAll() => Draft.PayAll();

    public void PayHalf() => Draft.PayHalf();

    public void SetReference(string? reference) => Draft.SetReference(reference);

    public void SetNote(string? note) => Draft.SetNote(note);

    /// <summary>Records the payment; the message for the dialog's error banner, empty when a field shows the problem, or null when saved.</summary>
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

        if (!View.Confirm(Draft.ConfirmText, "Trả nợ nhà cung cấp", "Lập phiếu chi"))
        {
            return string.Empty;
        }

        var request = Draft.BuildRequest();
        if (request.IsFailure)
        {
            return request.Error.Message;
        }

        var result = await UseAsync<ISupplierPaymentService, Result<SupplierPaymentDto>>(s => s.PayAsync(request.Value));
        if (result.IsSuccess)
        {
            Payment = result.Value;
            return null;
        }

        if (result.Error.Code == SupplierDebtErrors.DebtChangedCode || result.Error == SupplierDebtErrors.NoDebt)
        {
            return await RefreshDebtAsync() ?? result.Error.Message;
        }

        return result.Error.Message;
    }

    /// <summary>
    /// Re-reads the supplier's debt. Null when it is unchanged (or could not be read – the service still checks);
    /// otherwise the draft and view are updated and the banner text is returned.
    /// </summary>
    private async Task<string?> RefreshDebtAsync()
    {
        var payables = await UseAsync<ISupplierPaymentService, Result<IReadOnlyList<SupplierPayableDto>>>(s => s.ListPayablesAsync());
        if (payables.IsFailure || !ViewAlive)
        {
            return null;
        }

        var seen = Draft.Debt;
        var current = payables.Value.FirstOrDefault(p => p.SupplierId == Draft.Supplier.SupplierId)
            ?? Draft.Supplier with { DebtBalance = 0 };
        if (!Draft.RefreshDebt(current))
        {
            return null;
        }

        DebtRefreshed = true;
        View.Render();
        return current.DebtBalance <= 0
            ? $"{current.Name} không còn công nợ (có thể đã được trả ở máy khác). Đóng cửa sổ này và xem lại danh sách công nợ."
            : SupplierDebtErrors.DebtChanged(seen, current.DebtBalance).Message;
    }
}
