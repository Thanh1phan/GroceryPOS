using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Application.Partners;

/// <summary>
/// UI-free state of the "Thu nợ khách hàng" dialog (phiếu thu nợ PT): amount (pre-filled with the whole debt, never
/// more), cash or bank transfer, reference and note, the remaining debt and the confirmation text.
/// </summary>
public sealed class CustomerCollectionDraft
{
    public CustomerCollectionDraft(CustomerCreditDto customer)
    {
        Customer = customer ?? throw new ArgumentNullException(nameof(customer));
        Amount = Math.Max(0, customer.DebtBalance);
    }

    public CustomerCreditDto Customer { get; private set; }

    public decimal Amount { get; private set; }

    public PaymentMethod Method { get; private set; } = PaymentMethod.Cash;

    public string? Reference { get; private set; }

    public string? Note { get; private set; }

    public decimal Debt => Customer.DebtBalance;

    public decimal DebtAfter => Debt - Amount;

    public bool SettlesDebt => Amount > 0 && DebtAfter == 0;

    /// <summary>Half of the debt rounded to the nearest 1.000 ₫ (to the đồng for debts under 2.000 ₫), never above the debt.</summary>
    public decimal HalfAmount
    {
        get
        {
            if (Debt <= 0)
            {
                return 0;
            }

            var rounded = Math.Round(Debt / 2 / 1_000, MidpointRounding.AwayFromZero) * 1_000;
            if (rounded <= 0 || Debt < 2_000)
            {
                rounded = Math.Round(Debt / 2, 0, MidpointRounding.AwayFromZero);
            }

            return Math.Min(rounded, Debt);
        }
    }

    /// <summary>Cash goes into the cashier's open shift; a transfer does not touch the drawer.</summary>
    public string MethodHint => Method == PaymentMethod.Cash
        ? "Tiền mặt được cộng vào két của ca đang mở."
        : "Chuyển khoản không cộng vào két tiền mặt.";

    public string ReferencePlaceholder => Method == PaymentMethod.BankTransfer ? "Mã giao dịch chuyển khoản" : "Số chứng từ (không bắt buộc)";

    /// <summary>"Khách còn nợ: 150.000 ₫" or "Sau khi thu: khách hết nợ."</summary>
    public string AfterText => DebtAfter <= 0 ? "Sau khi thu: khách hết nợ." : $"Khách còn nợ: {Vnd.Format(DebtAfter)}";

    public string? Blocker => Amount <= 0
        ? "Số tiền phải lớn hơn 0."
        : Amount > Debt
            ? $"Không được vượt quá công nợ {Vnd.Format(Math.Max(0, Debt))}."
            : null;

    public bool CanSave => Blocker is null;

    public string ConfirmText =>
        $"Lập phiếu thu {Vnd.Format(Amount)} ({(Method == PaymentMethod.Cash ? "tiền mặt" : "chuyển khoản")}) – {Customer.Name} trả nợ?"
        + (SettlesDebt ? "\nSau phiếu thu này khách hết nợ." : $"\n{AfterText}");

    /// <summary>
    /// Takes the customer's current debt (re-read before collecting). An amount that was the whole old debt follows
    /// the new debt ("Thu hết" stays "thu hết"); any other amount is kept and re-checked by <see cref="Blocker"/>.
    /// Returns true when the debt changed.
    /// </summary>
    public bool RefreshDebt(CustomerCreditDto current)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (current.CustomerId != Customer.CustomerId)
        {
            throw new ArgumentException("Không phải cùng khách hàng.", nameof(current));
        }

        var changed = current.DebtBalance != Customer.DebtBalance;
        var wasAll = Amount == Customer.DebtBalance;
        Customer = current;
        if (changed && wasAll)
        {
            CollectAll();
        }

        return changed;
    }

    public void SetAmount(decimal amount) => Amount = Math.Max(0, Math.Round(amount, 0, MidpointRounding.AwayFromZero));

    public void CollectAll() => SetAmount(Debt);

    public void CollectHalf() => SetAmount(HalfAmount);

    public void SetMethod(PaymentMethod method)
    {
        if (method is not (PaymentMethod.Cash or PaymentMethod.BankTransfer))
        {
            throw new ArgumentOutOfRangeException(nameof(method), method, "Chỉ thu nợ bằng tiền mặt hoặc chuyển khoản.");
        }

        Method = method;
    }

    public void SetReference(string? reference) => Reference = Clean(reference);

    public void SetNote(string? note) => Note = Clean(note);

    public Result<CustomerPaymentRequest> BuildRequest() =>
        Blocker is { } blocker
            ? Error.Validation(blocker)
            : new CustomerPaymentRequest(Customer.CustomerId, Amount, Method, Reference, Note, ExpectedDebt: Debt);

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
