using System.Globalization;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Sales;
using GroceryPOS.Application.Shifts;
using GroceryPOS.Domain.Promotions;
using GroceryPOS.Domain.Sales;
using GroceryPOS.Presentation.Mvp;

namespace GroceryPOS.Presentation.Sales;

/// <summary>
/// Everything the Bán hàng screen shows next to the cart: member card, invoice totals, tender section, the message
/// above Thanh toán and which buttons work. Computed from the <see cref="PosCart"/> so the view only copies values.
/// </summary>
public sealed record PosBoard(
    IReadOnlyList<PosCartLine> Lines,
    bool CanEditLines,
    bool CanDiscountLines,
    string CustomerInfo,
    Tone CustomerTone,
    bool HasMember,
    bool CanUseMaxPoints,
    int PointsToRedeem,
    string Gross,
    string LineDiscounts,
    string InvoiceDiscount,
    string PointsDiscount,
    string Total,
    string Earn,
    bool CanDiscountInvoice,
    PaymentMethod Method,
    decimal? CashTendered,
    string? PaymentReference,
    IReadOnlyList<decimal> QuickCash,
    string Change,
    string Blocker,
    bool CanPay,
    string CreditInfo,
    Tone CreditTone,
    bool ShowOnAccount,
    bool CanToggleOnAccount,
    bool IsOnAccount,
    string ChangeCaption,
    Tone ChangeTone,
    bool CanShowTransferQr = false,
    string Promotions = "")
{
    public const string ShiftMissingBlocker = "Chưa mở ca bán hàng.";

    public bool IsCash => Method == PaymentMethod.Cash;

    /// <summary>The amount box: cash handed over, or the part paid now (any method) while "Ghi nợ" is on.</summary>
    public bool ShowTendered => IsCash || IsOnAccount;

    public string TenderCaption => IsOnAccount ? "Khách trả trước (để trống = ghi nợ hết)" : "Khách đưa";

    /// <param name="canDiscount">The cashier has <c>sales.discount</c>.</param>
    /// <param name="shiftMissing">The store requires an open shift and the cashier has none.</param>
    /// <param name="busy">A payment is being saved: Thanh toán stays off.</param>
    /// <param name="canSellOnCredit">The cashier has <c>sales.credit</c>: "Ghi nợ" and the member's credit are shown.</param>
    /// <param name="transferQr">There is a VietQR code for what the customer pays now.</param>
    public static PosBoard From(
        PosCart cart, bool canDiscount, bool shiftMissing, bool busy, bool canSellOnCredit = false, bool transferQr = false)
    {
        ArgumentNullException.ThrowIfNull(cart);
        var hasLines = !cart.IsEmpty;
        var member = cart.Customer;
        var (creditInfo, creditTone) = canSellOnCredit ? Credit(cart) : (string.Empty, Tone.Muted);
        var charging = cart.OnAccountAmount > 0;
        return new PosBoard(
            Lines: cart.Lines,
            CanEditLines: hasLines && !busy,
            CanDiscountLines: hasLines && canDiscount && !busy,
            CustomerInfo: member is null
                ? "Khách lẻ"
                : $"{member.Name} · {member.Code}\r\nĐiểm hiện có: {Points(member.LoyaltyPoints)} (đổi tối đa {Points(cart.MaxRedeemablePoints)})",
            CustomerTone: member is null ? Tone.Muted : Tone.Normal,
            HasMember: member is not null,
            CanUseMaxPoints: member is not null && cart.MaxRedeemablePoints > 0,
            PointsToRedeem: cart.PointsToRedeem,
            Gross: Vnd.Format(cart.GrossAmount),
            LineDiscounts: PosTexts.Minus(cart.LineDiscountTotal),
            InvoiceDiscount: PosTexts.Minus(cart.InvoiceDiscountAmount)
                + (cart.InvoiceDiscount is { IsNone: false } d ? $" ({PosTexts.FormatDiscount(d)})" : string.Empty),
            PointsDiscount: cart.PointsToRedeem > 0
                ? $"{PosTexts.Minus(cart.PointsDiscountAmount)} ({Points(cart.PointsToRedeem)} điểm)"
                : PosTexts.Minus(0),
            Total: Vnd.Format(cart.Total),
            Earn: member is null ? string.Empty : $"Khách được cộng {Points(cart.PointsToEarn)} điểm",
            CanDiscountInvoice: hasLines && canDiscount && !busy,
            Method: cart.PaymentMethod,
            CashTendered: cart.CashTendered,
            PaymentReference: cart.PaymentReference,
            QuickCash: !hasLines ? []
                : cart.IsOnAccount ? cart.SuggestPrepayments()
                : cart.PaymentMethod == PaymentMethod.Cash ? cart.SuggestCashAmounts()
                : [],
            Change: Vnd.Format(charging ? cart.OnAccountAmount : cart.Change),
            Blocker: shiftMissing ? ShiftMissingBlocker : hasLines ? cart.CheckoutBlocker ?? string.Empty : string.Empty,
            CanPay: !busy && cart.CanCheckout && !shiftMissing,
            CreditInfo: creditInfo,
            CreditTone: creditTone,
            ShowOnAccount: canSellOnCredit,
            CanToggleOnAccount: hasLines && !busy,
            IsOnAccount: cart.IsOnAccount,
            ChangeCaption: charging ? "Ghi nợ cho khách" : "Tiền thừa trả khách",
            ChangeTone: charging ? Tone.Warning : Tone.Success,
            CanShowTransferQr: transferQr && !busy,
            Promotions: PosTexts.Minus(cart.PromotionDiscountTotal)
                + (cart.AppliedPromotions.Count > 0 ? $" ({string.Join(", ", cart.AppliedPromotions.Select(p => p.Code))})" : string.Empty));
    }

    /// <summary>Đang nợ / hạn mức / còn được nợ – or the debt this sale leads to while "Ghi nợ" is on.</summary>
    private static (string Text, Tone Tone) Credit(PosCart cart)
    {
        if (cart.Customer is not { } member || (!member.AllowsCredit && member.DebtBalance <= 0))
        {
            return (string.Empty, Tone.Muted);
        }

        if (!member.AllowsCredit)
        {
            return ($"Đang nợ {Vnd.Format(member.DebtBalance)} · không cho ghi nợ thêm", Tone.Warning);
        }

        if (cart.OnAccountAmount > 0)
        {
            var over = cart.DebtAfterSale > member.CreditLimit;
            return (
                $"Nợ sau hóa đơn {Vnd.Format(cart.DebtAfterSale)} / hạn mức {Vnd.Format(member.CreditLimit)}",
                over ? Tone.Danger : Tone.Warning);
        }

        return (
            $"Đang nợ {Vnd.Format(member.DebtBalance)} / hạn mức {Vnd.Format(member.CreditLimit)} · còn được nợ {Vnd.Format(member.AvailableCredit)}",
            member.AvailableCredit <= 0 ? Tone.Danger : Tone.Muted);
    }

    private static string Points(int points) => points.ToString("#,0", Vnd.Culture);
}

/// <summary>The shift line above the scan box: the open shift, why selling is blocked, or "Chưa mở ca" with the Mở ca button.</summary>
public sealed record PosShiftBar(string Text, Tone Tone, bool ShowOpenButton)
{
    public static PosShiftBar Checking { get; } = new("Đang kiểm tra ca làm việc…", Tone.Muted, false);

    /// <param name="problem">Why the shift could not be read (e.g. no shift permission); null when it was read.</param>
    public static PosShiftBar From(ShiftSummaryDto? shift, string? problem, SalesOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (shift is not null)
        {
            var openedAt = shift.OpenedAt.ToOffset(options.StoreUtcOffset).ToString("HH:mm dd/MM", CultureInfo.InvariantCulture);
            return new($"Ca {shift.Code} · mở lúc {openedAt} · tiền đầu ca {Vnd.Format(shift.OpeningFloat)}", Tone.Muted, false);
        }

        if (problem is not null)
        {
            return options.RequireOpenShift
                ? new($"Không thể bán hàng: {problem}", Tone.Danger, false)
                : new(problem, Tone.Muted, false);
        }

        return options.RequireOpenShift
            ? new("Chưa mở ca – cần mở ca trước khi thanh toán.", Tone.Warning, true)
            : new("Chưa mở ca.", Tone.Muted, true);
    }
}

/// <summary>Status-line and confirmation texts of the Bán hàng screen.</summary>
public static class PosTexts
{
    public const string Ready = "Sẵn sàng bán hàng.";

    public const string NoDiscountPermission = "Bạn không có quyền giảm giá khi bán.";

    public const string NoCreditPermission = "Bạn không có quyền bán ghi nợ.";

    public const string NoTransferAccount = "Chưa có tài khoản nhận chuyển khoản – nhập ở Cấu hình › Chuyển khoản.";

    public const string ChooseTransferFirst = "Chọn \"Chuyển khoản\" và số tiền khách trả trước khi hiện mã QR.";

    public const string CreditNeedsCustomer = "Chọn khách hàng (F5) trước khi ghi nợ.";

    public static string Minus(decimal amount) => amount == 0 ? Vnd.Format(0) : "−" + Vnd.Format(amount);

    public static string FormatDiscount(DiscountInput discount)
    {
        ArgumentNullException.ThrowIfNull(discount);
        return discount.Kind == DiscountKind.Percent
            ? $"{discount.Value.ToString("0.##", Vnd.Culture)}%"
            : Vnd.Format(discount.Value);
    }

    public static string Quantity(decimal quantity) => quantity.ToString("0.###", Vnd.Culture);

    /// <summary>"Đã thêm … × 2 – 30.000 ₫", flagged when the cart now asks for more than is in stock.</summary>
    public static (string Text, Tone Tone) Added(PosCartLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var unit = line.Product.IsBaseUnit ? string.Empty : $" {line.Unit}";
        var text = $"Đã thêm {line.Name} × {Quantity(line.Quantity)}{unit} – {Vnd.Format(line.NetAmount)}";
        if (line.ExceedsStock)
        {
            return OverStock(text, line);
        }

        if (line.Promotion is { } promotion)
        {
            text += $" · KM: {promotion.Name}";
        }

        return (line.Product.HasUnits ? $"{text} · Ctrl+U bán theo {line.Product.NextUnit().Unit}" : text, Tone.Success);
    }

    /// <summary>"Bỏ khuyến mãi KM0003 … vì đã giảm giá tay" after F6 on a line that had a promotion.</summary>
    public static string PromotionDropped(PosCartLine line, AppliedPromotion promotion)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(promotion);
        return $"{line.Name}: đã giảm giá tay nên không còn áp dụng khuyến mãi {promotion.Code} · {promotion.Name} (không cộng dồn).";
    }

    /// <summary>"Bia Tiger: 1 thùng (= 24 lon) – 340.000 ₫" after switching units.</summary>
    public static (string Text, Tone Tone) UnitChanged(PosCartLine line, bool discountDropped)
    {
        ArgumentNullException.ThrowIfNull(line);
        var inBase = line.Product.IsBaseUnit ? string.Empty : $" (= {Quantity(line.BaseQuantity)} {line.Product.BaseUnitName})";
        var text = $"{line.Name}: {Quantity(line.Quantity)} {line.Unit}{inBase} – {Vnd.Format(line.NetAmount)}";
        if (discountDropped)
        {
            text += " · đã bỏ giảm giá của đơn vị cũ";
        }

        return line.ExceedsStock ? OverStock(text, line) : (text, discountDropped ? Tone.Warning : Tone.Success);
    }

    private static (string Text, Tone Tone) OverStock(string text, PosCartLine line)
    {
        var unit = line.Product.HasUnits ? $" {line.Product.BaseUnitName}" : string.Empty;
        return ($"{text} (vượt tồn kho: còn {Quantity(line.Product.StockQuantity)}{unit})", Tone.Warning);
    }

    /// <summary>Success line after a payment: code, total, change, points earned and items running low.</summary>
    public static string Paid(CheckoutReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        var text = $"✔ {receipt.Code}: {Vnd.Format(receipt.Total)}";
        if (receipt.PromotionDiscount > 0)
        {
            text += $" · KM {Vnd.Format(receipt.PromotionDiscount)}";
        }

        if (receipt.Change > 0)
        {
            text += $" · Tiền thừa {Vnd.Format(receipt.Change)}";
        }

        if (receipt.OnAccountAmount > 0)
        {
            text += $" · Ghi nợ {Vnd.Format(receipt.OnAccountAmount)}";
            if (receipt.CustomerDebtBalance is { } debt)
            {
                text += $" (tổng nợ {Vnd.Format(debt)})";
            }
        }

        if (receipt.PointsEarned > 0)
        {
            text += $" · +{receipt.PointsEarned.ToString("#,0", Vnd.Culture)} điểm";
        }

        if (receipt.LowStockAlerts.Count > 0)
        {
            text += $" · Sắp hết: {string.Join(", ", receipt.LowStockAlerts.Take(3).Select(a => a.ProductName))}";
        }

        return text;
    }

    /// <summary>Caption of the Đơn chờ button: "Đơn chờ (F11) · 2" when orders are waiting.</summary>
    public static string ParkedCaption(int count) => count > 0 ? $"Đơn chờ (F11) · {count}" : "Đơn chờ (F11)";

    /// <summary>The question before leaving the screen with an unpaid cart.</summary>
    public static string LeaveQuestion(PosCart cart)
    {
        ArgumentNullException.ThrowIfNull(cart);
        return $"Đơn hàng đang bán ({cart.Lines.Count} sản phẩm, {Vnd.Format(cart.Total)}) chưa thanh toán. " +
            "Rời màn hình Bán hàng sẽ bỏ đơn này. (Chọn \"Tiếp tục bán\" rồi nhấn F10 nếu muốn lưu tạm đơn.)";
    }
}
