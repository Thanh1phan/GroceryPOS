using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Partners;
using GroceryPOS.Presentation.Mvp;

namespace GroceryPOS.Presentation.Partners;

/// <summary>A row of the "Khách đang nợ" tab.</summary>
public sealed record CustomerReceivableRow(
    int CustomerId,
    string Code,
    string Name,
    string? Phone,
    decimal DebtBalance,
    decimal CreditLimit,
    DateTime? LastActivityAt)
{
    public bool IsOverLimit => DebtBalance > CreditLimit;

    /// <summary>"Hạn mức" cell: the limit, or "Không cho nợ" when credit is off.</summary>
    public string LimitText => CreditLimit > 0 ? Vnd.Format(CreditLimit) : "Không cho nợ";

    /// <summary>"Trạng thái" cell.</summary>
    public string StatusText => IsOverLimit
        ? $"Vượt hạn mức {Vnd.Format(DebtBalance - CreditLimit)}"
        : $"Còn được nợ {Vnd.Format(CreditLimit - DebtBalance)}";

    public Tone StatusTone => IsOverLimit ? Tone.Danger : Tone.Normal;

    public static CustomerReceivableRow From(CustomerReceivableDto r, TimeSpan storeOffset)
    {
        ArgumentNullException.ThrowIfNull(r);
        return new CustomerReceivableRow(
            r.CustomerId, r.Code, r.Name, r.Phone, r.DebtBalance, r.CreditLimit, r.LastActivityAt?.ToOffset(storeOffset).DateTime);
    }
}

/// <summary>A row of the "Phiếu thu nợ" tab, with the date already in store time.</summary>
public sealed record CustomerPaymentRow(
    int Id,
    string Code,
    DateTime PaidAt,
    int CustomerId,
    string CustomerName,
    string MethodName,
    decimal Amount,
    decimal DebtAfter,
    string? Reference,
    bool IsCancelled,
    string? CancelReason)
{
    /// <summary>"Đã thu", or "Đã hủy: lý do".</summary>
    public string StatusName => IsCancelled
        ? $"Đã hủy{(string.IsNullOrWhiteSpace(CancelReason) ? string.Empty : $": {CancelReason}")}"
        : "Đã thu";

    public Tone RowTone => IsCancelled ? Tone.Muted : Tone.Normal;

    public Tone StatusTone => IsCancelled ? Tone.Danger : Tone.Success;

    public static CustomerPaymentRow From(CustomerPaymentDto p, TimeSpan storeOffset)
    {
        ArgumentNullException.ThrowIfNull(p);
        return new CustomerPaymentRow(
            p.Id, p.Code, p.PaidAt.ToOffset(storeOffset).DateTime, p.CustomerId, p.CustomerName, p.MethodName,
            p.Amount, p.DebtAfter, p.Reference, p.IsCancelled, p.CancelReason);
    }
}

/// <summary>
/// The four KPI cards of the Công nợ KH screen. A part is null when it could not be loaded, so the card shows "–"
/// with a reason instead of a misleading 0.
/// </summary>
public sealed record CustomerDebtSummary(IReadOnlyList<CustomerReceivableRow>? Receivables, IReadOnlyList<CustomerPaymentRow>? Payments)
{
    public static readonly CustomerDebtSummary Empty = new(null, null);

    public decimal TotalDebt => Receivables?.Sum(r => r.DebtBalance) ?? 0;

    public decimal CollectedAmount => Payments?.Where(p => !p.IsCancelled).Sum(p => p.Amount) ?? 0;

    public int OverLimitCount => Receivables?.Count(r => r.IsOverLimit) ?? 0;

    public CustomerReceivableRow? Largest =>
        Receivables?.OrderByDescending(r => r.DebtBalance).ThenBy(r => r.Name, StringComparer.Ordinal).FirstOrDefault();

    public string TotalText => Receivables is null ? "–" : Vnd.Format(TotalDebt);

    public string TotalNote => Receivables switch
    {
        null => "Không tải được công nợ",
        { Count: 0 } => "Không khách nào đang nợ",
        { Count: var n } => $"{Count(n)} khách đang nợ",
    };

    public string CollectedText => Payments is null ? "–" : Vnd.Format(CollectedAmount);

    public string CollectedNote
    {
        get
        {
            if (Payments is null)
            {
                return "Không tải được phiếu thu";
            }

            var valid = Payments.Count(p => !p.IsCancelled);
            var cancelled = Payments.Count - valid;
            return $"{Count(valid)} phiếu thu" + (cancelled > 0 ? $" · {Count(cancelled)} phiếu đã hủy" : string.Empty);
        }
    }

    public string OverLimitText => Receivables is null ? "–" : Count(OverLimitCount);

    public string OverLimitNote => Receivables switch
    {
        null => "Không tải được công nợ",
        _ when OverLimitCount == 0 => "Không khách nào vượt hạn mức",
        _ => $"vượt tổng {Vnd.Format(Receivables.Where(r => r.IsOverLimit).Sum(r => r.DebtBalance - r.CreditLimit))}",
    };

    /// <summary>Over-limit card turns red when any customer is above their limit.</summary>
    public Tone OverLimitTone => OverLimitCount > 0 ? Tone.Danger : Tone.Normal;

    public string LargestText => Largest is { } top ? Vnd.Format(top.DebtBalance) : "–";

    public string? LargestNote => Largest?.Name;

    private static string Count(int value) => value.ToString("#,0", Vnd.Culture);
}
