using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Domain.Partners;

/// <summary>What changed a customer's debt (sổ công nợ khách hàng).</summary>
public enum CustomerDebtKind
{
    /// <summary>Bán ghi nợ – part or all of an invoice put on account.</summary>
    Sale = 1,

    /// <summary>Hủy hóa đơn – a voided invoice takes its unpaid part off the account.</summary>
    SaleVoid = 2,

    /// <summary>Trả hàng – the refund of a return is set against the invoice's unpaid part.</summary>
    SaleReturn = 3,

    /// <summary>Thu nợ – phiếu thu <c>PT{yyMMdd}-{0001}</c>.</summary>
    Payment = 4,

    /// <summary>Hủy phiếu thu – a mistaken collection is reversed and the debt comes back.</summary>
    PaymentCancelled = 5,

    /// <summary>Điều chỉnh – nợ cũ carried over from the paper notebook, or a correction, with a reason.</summary>
    Adjustment = 6,
}

public static class CustomerDebtLabels
{
    public static string Of(CustomerDebtKind kind) => kind switch
    {
        CustomerDebtKind.Sale => "Bán ghi nợ",
        CustomerDebtKind.SaleVoid => "Hủy hóa đơn",
        CustomerDebtKind.SaleReturn => "Trả hàng",
        CustomerDebtKind.Payment => "Thu nợ",
        CustomerDebtKind.PaymentCancelled => "Hủy phiếu thu",
        CustomerDebtKind.Adjustment => "Điều chỉnh",
        _ => kind.ToString(),
    };
}

/// <summary>
/// One line of a customer's debt journal. Every change to <see cref="Customer.DebtBalance"/> goes through one of the
/// factories here, which apply the change and record the balance after it – so the ledger is read, never rebuilt.
/// <see cref="Amount"/> is signed: positive raises the debt, negative lowers it.
/// </summary>
public sealed class CustomerDebtTransaction : Entity
{
    private CustomerDebtTransaction()
    {
    }

    private CustomerDebtTransaction(
        Customer customer,
        CustomerDebtKind kind,
        decimal amount,
        DateTimeOffset occurredAt,
        int userId,
        string? documentCode,
        string? note)
    {
        if (customer.IsTransient)
        {
            throw new DomainException("customer_debt.customer", "Khách hàng chưa được lưu.");
        }

        if (userId <= 0)
        {
            throw new DomainException("customer_debt.user", "Thiếu thông tin người thực hiện.");
        }

        customer.ChangeDebt(amount);
        CustomerId = customer.Id;
        Kind = kind;
        Amount = amount;
        BalanceAfter = customer.DebtBalance;
        OccurredAt = occurredAt;
        UserId = userId;
        DocumentCode = Guard.Optional(documentCode, 32);
        Note = Guard.Optional(note);
    }

    public int CustomerId { get; private set; }
    public CustomerDebtKind Kind { get; private set; }

    /// <summary>Signed change in VND: + nợ tăng, − nợ giảm.</summary>
    public decimal Amount { get; private set; }

    /// <summary>Customer debt right after this change.</summary>
    public decimal BalanceAfter { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }
    public int UserId { get; private set; }

    /// <summary>Invoice, return or payment code the change came from.</summary>
    public string? DocumentCode { get; private set; }

    public string? Note { get; private set; }

    public decimal BalanceBefore => BalanceAfter - Amount;

    /// <summary>Puts <paramref name="amount"/> of an invoice on the customer's account, within the credit limit.</summary>
    public static CustomerDebtTransaction Charge(Customer customer, decimal amount, DateTimeOffset at, int userId, string saleCode)
    {
        ArgumentNullException.ThrowIfNull(customer);
        customer.EnsureCanCharge(amount);
        return new CustomerDebtTransaction(customer, CustomerDebtKind.Sale, amount, at, userId, saleCode, note: null);
    }

    /// <summary>
    /// Takes up to <paramref name="maxAmount"/> off the debt for a voided or returned invoice. Never goes below zero:
    /// when the customer has already paid, the excess is money to give back, not debt. Returns null when nothing applies.
    /// </summary>
    public static CustomerDebtTransaction? Reverse(
        Customer customer,
        CustomerDebtKind kind,
        decimal maxAmount,
        DateTimeOffset at,
        int userId,
        string documentCode,
        string? note = null)
    {
        ArgumentNullException.ThrowIfNull(customer);
        if (kind is not (CustomerDebtKind.SaleVoid or CustomerDebtKind.SaleReturn))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Only voids and returns reverse a charge.");
        }

        var applied = Math.Min(Money.Round(maxAmount), customer.DebtBalance);
        return applied <= 0
            ? null
            : new CustomerDebtTransaction(customer, kind, -applied, at, userId, documentCode, note);
    }

    /// <summary>Records a collection; use <see cref="CustomerPayment.Collect"/>, which also creates the slip.</summary>
    internal static CustomerDebtTransaction Payment(Customer customer, decimal amount, DateTimeOffset at, int userId, string paymentCode, string? note)
    {
        if (amount <= 0 || amount != Money.Round(amount))
        {
            throw new DomainException("customer_payment.amount", "Số tiền thu phải là số nguyên đồng lớn hơn 0.");
        }

        if (customer.DebtBalance <= 0)
        {
            throw new DomainException("customer_payment.no_debt", $"Khách hàng \"{customer.Name}\" không còn nợ.");
        }

        if (amount > customer.DebtBalance)
        {
            throw new DomainException(
                "customer_payment.amount",
                $"Số tiền thu vượt quá công nợ hiện tại ({Money.Format(customer.DebtBalance)}).");
        }

        return new CustomerDebtTransaction(customer, CustomerDebtKind.Payment, -amount, at, userId, paymentCode, note);
    }

    internal static CustomerDebtTransaction PaymentCancelled(Customer customer, decimal amount, DateTimeOffset at, int userId, string paymentCode, string reason) =>
        new(customer, CustomerDebtKind.PaymentCancelled, amount, at, userId, paymentCode, reason);

    /// <summary>
    /// Manual change with a reason: nợ cũ ghi sổ tay when the store starts using the app, or a correction.
    /// Not limited by the credit limit (it records debt that already exists); a decrease cannot exceed the debt.
    /// </summary>
    public static CustomerDebtTransaction Adjust(Customer customer, decimal change, DateTimeOffset at, int userId, string? reason)
    {
        ArgumentNullException.ThrowIfNull(customer);
        if (change == 0 || change != Money.Round(change))
        {
            throw new DomainException("customer_debt.amount", "Số tiền điều chỉnh phải là số nguyên đồng khác 0.");
        }

        var trimmed = Guard.NotEmpty(reason, "customer_debt.reason", "Vui lòng nhập lý do điều chỉnh công nợ.", 500);
        if (-change > customer.DebtBalance)
        {
            throw new DomainException(
                "customer_debt.amount",
                $"Không thể giảm nhiều hơn công nợ hiện tại ({Money.Format(customer.DebtBalance)}).");
        }

        return new CustomerDebtTransaction(customer, CustomerDebtKind.Adjustment, change, at, userId, documentCode: null, trimmed);
    }
}
