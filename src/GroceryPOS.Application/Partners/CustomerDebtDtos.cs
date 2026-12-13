using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Domain.Partners;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Application.Partners;

/// <summary>A customer's credit position (hạn mức / đang nợ / còn được nợ), shown at checkout and on the customer screen.</summary>
public sealed record CustomerCreditDto(
    int CustomerId,
    string Code,
    string Name,
    string? Phone,
    decimal CreditLimit,
    decimal DebtBalance,
    decimal AvailableCredit,
    bool IsActive)
{
    public bool AllowsCredit => CreditLimit > 0;

    /// <summary>Debt above the limit (after the limit was lowered, or debt carried over from the notebook).</summary>
    public bool IsOverLimit => DebtBalance > CreditLimit;

    public static CustomerCreditDto From(Customer customer) => new(
        customer.Id,
        customer.Code,
        customer.Name,
        customer.Phone,
        customer.CreditLimit,
        customer.DebtBalance,
        customer.AvailableCredit,
        customer.IsActive);
}

/// <summary>A customer who owes the store money (danh sách công nợ phải thu).</summary>
public sealed record CustomerReceivableDto(
    int CustomerId,
    string Code,
    string Name,
    string? Phone,
    decimal DebtBalance,
    decimal CreditLimit,
    DateTimeOffset? LastActivityAt)
{
    public bool IsOverLimit => DebtBalance > CreditLimit;
}

/// <summary>Receivables list with its totals.</summary>
public sealed record CustomerReceivablesDto(IReadOnlyList<CustomerReceivableDto> Items, decimal TotalDebt, int OverLimitCount);

/// <summary>
/// Collect part or all of a customer's debt (phiếu thu nợ). <paramref name="ExpectedDebt"/> is the debt the cashier saw;
/// when set and the stored debt differs (a sale on account or a collection on another machine meanwhile) the collection
/// is refused with <see cref="CustomerDebtErrors.DebtChanged"/>.
/// </summary>
public sealed record CustomerPaymentRequest(
    int CustomerId,
    decimal Amount,
    PaymentMethod Method = PaymentMethod.Cash,
    string? Reference = null,
    string? Note = null,
    decimal? ExpectedDebt = null);

public sealed record CustomerPaymentDto(
    int Id,
    string Code,
    int CustomerId,
    string CustomerName,
    decimal Amount,
    PaymentMethod Method,
    string MethodName,
    DateTimeOffset PaidAt,
    string? Reference,
    string? Note,
    decimal DebtBefore,
    decimal DebtAfter,
    int? ShiftId,
    bool IsCancelled,
    DateTimeOffset? CancelledAt,
    string? CancelReason);

/// <summary>One line of the customer debt ledger (sổ chi tiết công nợ khách hàng).</summary>
public sealed record CustomerDebtEntry(
    DateTimeOffset Timestamp,
    CustomerDebtKind Kind,
    string KindName,
    string? DocumentCode,
    string? Description,
    decimal Increase,
    decimal Decrease,
    decimal Balance);

public sealed record CustomerDebtLedgerDto(
    int CustomerId,
    string CustomerName,
    DateTimeOffset From,
    DateTimeOffset To,
    decimal OpeningBalance,
    decimal TotalIncrease,
    decimal TotalDecrease,
    decimal ClosingBalance,
    IReadOnlyList<CustomerDebtEntry> Entries);

public static class CustomerDebtErrors
{
    public static readonly Error PaymentNotFound = Error.NotFound("Không tìm thấy phiếu thu nợ.");

    public static readonly Error NoDebt = Error.Conflict("Khách hàng không còn nợ.");

    public static readonly Error CollectForbidden = Error.Forbidden("Bạn không có quyền thu nợ khách hàng.");

    public static readonly Error CreditForbidden =
        Error.Forbidden("Bạn không có quyền đặt hạn mức ghi nợ, điều chỉnh công nợ hoặc hủy phiếu thu.");

    public static readonly Error ViewForbidden = Error.Forbidden("Bạn không có quyền xem công nợ khách hàng.");

    public static readonly Error NoOpenShiftForCash =
        Error.Conflict("Bạn chưa mở ca nên không thể thu tiền mặt vào két. Vui lòng mở ca hoặc thu bằng chuyển khoản.");

    public static readonly Error InvalidPeriod = Error.Validation("Khoảng thời gian không hợp lệ.");

    /// <summary>Code of <see cref="DebtChanged"/>, for callers that refresh the collection dialog.</summary>
    public const string DebtChangedCode = "customer.debt_changed";

    public static Error DebtChanged(decimal seen, decimal current) =>
        new(DebtChangedCode, $"Công nợ của khách đã thay đổi từ {Vnd.Format(seen)} thành {Vnd.Format(current)} (có hóa đơn ghi nợ hoặc phiếu thu mới). Vui lòng kiểm tra lại số tiền trước khi lập phiếu thu.");
}
