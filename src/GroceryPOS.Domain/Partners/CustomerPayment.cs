using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Domain.Partners;

/// <summary>
/// A collection of customer debt (phiếu thu nợ khách hàng, <c>PT{yyMMdd}-{0001}</c>). Created with <see cref="Collect"/>,
/// which lowers <see cref="Customer.DebtBalance"/>; a mistaken slip is reversed with <see cref="Cancel"/> – slips are
/// never edited or deleted. Cash collected at the counter is tied to the cashier's shift (<see cref="ShiftId"/>).
/// </summary>
public sealed class CustomerPayment : Entity
{
    private CustomerPayment()
    {
    }

    private CustomerPayment(
        string code,
        Customer customer,
        decimal amount,
        PaymentMethod method,
        DateTimeOffset paidAt,
        int userId,
        int? shiftId,
        string? reference,
        string? note)
    {
        Code = code;
        CustomerId = customer.Id;
        Amount = amount;
        Method = method;
        PaidAt = paidAt;
        UserId = userId;
        ShiftId = shiftId;
        Reference = Guard.Optional(reference, 50);
        Note = Guard.Optional(note);
    }

    public string Code { get; private set; } = string.Empty;
    public int CustomerId { get; private set; }
    public decimal Amount { get; private set; }
    public PaymentMethod Method { get; private set; }
    public DateTimeOffset PaidAt { get; private set; }
    public int UserId { get; private set; }

    /// <summary>Shift whose drawer received the cash (null for transfers or when no shift was open).</summary>
    public int? ShiftId { get; private set; }

    /// <summary>Bank transaction number, if any.</summary>
    public string? Reference { get; private set; }

    public string? Note { get; private set; }

    /// <summary>Customer debt just before / after this collection (for the printed slip).</summary>
    public decimal DebtBefore { get; private set; }

    public decimal DebtAfter { get; private set; }

    public bool IsCancelled { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }
    public int? CancelledById { get; private set; }
    public string? CancelReason { get; private set; }

    /// <summary>Collects <paramref name="amount"/> of the customer's debt in cash or by bank transfer.</summary>
    public static (CustomerPayment Payment, CustomerDebtTransaction Transaction) Collect(
        string code,
        Customer customer,
        decimal amount,
        PaymentMethod method,
        DateTimeOffset paidAt,
        int userId,
        int? shiftId = null,
        string? reference = null,
        string? note = null)
    {
        ArgumentNullException.ThrowIfNull(customer);
        code = Guard.NotEmpty(code, "customer_payment.code", "Số phiếu thu không được để trống", 32).ToUpperInvariant();
        if (method is not (PaymentMethod.Cash or PaymentMethod.BankTransfer))
        {
            throw new DomainException("customer_payment.method", "Chỉ thu nợ bằng tiền mặt hoặc chuyển khoản.");
        }

        var payment = new CustomerPayment(code, customer, amount, method, paidAt, userId, shiftId, reference, note);
        var transaction = CustomerDebtTransaction.Payment(customer, amount, paidAt, userId, code, payment.Note);
        payment.DebtBefore = transaction.BalanceBefore;
        payment.DebtAfter = transaction.BalanceAfter;
        return (payment, transaction);
    }

    /// <summary>Reverses a mistaken collection: the amount goes back onto the customer's debt.</summary>
    public CustomerDebtTransaction Cancel(Customer customer, DateTimeOffset cancelledAt, int userId, string? reason)
    {
        ArgumentNullException.ThrowIfNull(customer);
        if (customer.Id != CustomerId)
        {
            throw new DomainException("customer_payment.customer", "Phiếu thu không thuộc khách hàng này.");
        }

        if (IsCancelled)
        {
            throw new DomainException("customer_payment.cancelled", $"Phiếu thu {Code} đã bị hủy trước đó.");
        }

        if (cancelledAt < PaidAt)
        {
            throw new DomainException("customer_payment.time", "Thời điểm hủy không hợp lệ.");
        }

        if (userId <= 0)
        {
            throw new DomainException("customer_payment.user", "Thiếu thông tin người hủy phiếu.");
        }

        var trimmedReason = Guard.NotEmpty(reason, "customer_payment.reason", "Vui lòng nhập lý do hủy phiếu thu.", 500);
        var transaction = CustomerDebtTransaction.PaymentCancelled(customer, Amount, cancelledAt, userId, Code, trimmedReason);
        IsCancelled = true;
        CancelledAt = cancelledAt;
        CancelledById = userId;
        CancelReason = trimmedReason;
        return transaction;
    }
}
