using GroceryPOS.Application.Formatting;

namespace GroceryPOS.Application.Partners;

/// <summary>What the "Hạn mức &amp; công nợ" dialog does to the debt besides the limit.</summary>
public enum DebtAdjustmentMode
{
    /// <summary>Only the credit limit changes.</summary>
    None,

    /// <summary>Ghi thêm nợ – nợ cũ from the paper notebook, or a sale that was not entered.</summary>
    Increase,

    /// <summary>Giảm nợ – a correction (wrongly recorded debt, write-off); money actually received goes through Thu nợ.</summary>
    Decrease,
}

/// <summary>
/// UI-free state of the "Hạn mức &amp; công nợ" dialog: the credit limit (0 = no selling on account) and an optional
/// debt adjustment with a required reason, the live preview of the debt and available credit after saving,
/// field blockers and the confirmation text.
/// </summary>
public sealed class CustomerCreditDraft
{
    /// <summary>One-click reasons for raising the debt.</summary>
    public static readonly IReadOnlyList<string> IncreaseReasons = ["Nợ cũ chuyển từ sổ tay", "Hóa đơn ghi nợ chưa nhập máy"];

    /// <summary>One-click reasons for lowering the debt (money received is a phiếu thu, not an adjustment).</summary>
    public static readonly IReadOnlyList<string> DecreaseReasons = ["Ghi nhầm công nợ", "Xóa nợ khó đòi", "Bớt nợ cho khách"];

    public CustomerCreditDraft(CustomerCreditDto customer)
    {
        Customer = customer ?? throw new ArgumentNullException(nameof(customer));
        Limit = customer.CreditLimit;
    }

    public CustomerCreditDto Customer { get; }

    public decimal Limit { get; private set; }

    public DebtAdjustmentMode Mode { get; private set; }

    public decimal AdjustAmount { get; private set; }

    public string? Reason { get; private set; }

    public decimal Debt => Customer.DebtBalance;

    public bool LimitChanged => Limit != Customer.CreditLimit;

    public bool Adjusting => Mode != DebtAdjustmentMode.None;

    /// <summary>Signed change sent to the service (positive raises the debt).</summary>
    public decimal Change => Mode switch
    {
        DebtAdjustmentMode.Increase => AdjustAmount,
        DebtAdjustmentMode.Decrease => -AdjustAmount,
        _ => 0,
    };

    public decimal DebtAfter => Debt + Change;

    public decimal AvailableAfter => Math.Max(0, Limit - DebtAfter);

    public bool HasChanges => LimitChanged || Adjusting;

    public IReadOnlyList<string> ReasonSuggestions => Mode == DebtAdjustmentMode.Decrease ? DecreaseReasons : IncreaseReasons;

    /// <summary>"Hạn mức 2.000.000 ₫ · đang nợ 500.000 ₫ · còn được nợ 1.500.000 ₫" (as stored now).</summary>
    public string CurrentLine => Customer.AllowsCredit
        ? $"Hạn mức {Vnd.Format(Customer.CreditLimit)} · đang nợ {Vnd.Format(Debt)} · còn được nợ {Vnd.Format(Customer.AvailableCredit)}"
        : $"Chưa cho mua ghi nợ · đang nợ {Vnd.Format(Debt)}";

    public string? LimitBlocker => Limit < 0 ? "Hạn mức không được âm." : null;

    public string? AmountBlocker => Mode switch
    {
        DebtAdjustmentMode.None => null,
        _ when AdjustAmount <= 0 => "Nhập số tiền điều chỉnh lớn hơn 0.",
        DebtAdjustmentMode.Decrease when AdjustAmount > Debt => $"Không thể giảm nhiều hơn công nợ hiện tại ({Vnd.Format(Debt)}).",
        _ => null,
    };

    public string? ReasonBlocker => Adjusting && Reason is null ? "Vui lòng nhập lý do điều chỉnh công nợ." : null;

    public bool CanSave => HasChanges && LimitBlocker is null && AmountBlocker is null && ReasonBlocker is null;

    /// <summary>The preview line under the form and its tone (amber when the debt ends above the limit).</summary>
    public (string Text, bool Warning) Preview
    {
        get
        {
            if (Limit <= 0)
            {
                return (DebtAfter > 0
                    ? $"Hạn mức 0 ₫: khách không mua ghi nợ được nữa, vẫn còn nợ {Vnd.Format(DebtAfter)}."
                    : "Hạn mức 0 ₫: khách không được mua ghi nợ.", DebtAfter > 0);
            }

            if (DebtAfter > Limit)
            {
                return ($"Công nợ {Vnd.Format(DebtAfter)} vượt hạn mức {Vnd.Format(Limit)} – chỉ bán ghi nợ lại khi khách trả bớt.", true);
            }

            return ($"Sau khi lưu: nợ {Vnd.Format(DebtAfter)} · còn được nợ {Vnd.Format(AvailableAfter)}", false);
        }
    }

    public string ConfirmText
    {
        get
        {
            var lines = new List<string>();
            if (LimitChanged)
            {
                lines.Add(Limit <= 0
                    ? $"Tắt bán ghi nợ cho {Customer.Name} (hạn mức {Vnd.Format(Customer.CreditLimit)} → 0 ₫)."
                    : $"Hạn mức ghi nợ của {Customer.Name}: {Vnd.Format(Customer.CreditLimit)} → {Vnd.Format(Limit)}.");
            }

            if (Adjusting)
            {
                lines.Add($"{(Mode == DebtAdjustmentMode.Increase ? "Ghi thêm nợ" : "Giảm nợ")} {Vnd.Format(AdjustAmount)}: " +
                          $"{Vnd.Format(Debt)} → {Vnd.Format(DebtAfter)}. Lý do: {Reason}.");
            }

            return string.Join("\n", lines) + "\nLưu thay đổi?";
        }
    }

    public void SetLimit(decimal limit) => Limit = Math.Round(limit, 0, MidpointRounding.AwayFromZero);

    public void SetMode(DebtAdjustmentMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, null);
        }

        Mode = mode;
    }

    public void SetAdjustAmount(decimal amount) => AdjustAmount = Math.Max(0, Math.Round(amount, 0, MidpointRounding.AwayFromZero));

    public void SetReason(string? reason) => Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
}
