using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Payments;

namespace GroceryPOS.Application.Sales;

public enum CustomerDisplayMode
{
    /// <summary>No sale in progress: store name and a greeting.</summary>
    Welcome,

    /// <summary>Items are being scanned: last item, item count and amount to pay.</summary>
    Shopping,

    /// <summary>Right after payment: total, paid and change, until the next scan.</summary>
    ThankYou,
}

/// <summary>
/// What the customer-facing screen (màn hình khách) shows. Built from the cart on every change, so the screen
/// itself is a dumb renderer. All texts are final Vietnamese strings.
/// </summary>
public sealed record CustomerDisplayState(
    CustomerDisplayMode Mode,
    string Headline,
    string? LastItemName,
    string? LastItemDetail,
    IReadOnlyList<CustomerDisplayLine> Lines,
    string ItemsText,
    string? DiscountText,
    string? MemberText,
    string AmountCaption,
    decimal Amount,
    string? FooterText)
{
    public string AmountText => Vnd.Format(Amount);

    /// <summary>Cart lines older than <see cref="Lines"/> (left out by <c>maxLines</c>), so the screen can say "… và n mặt hàng trước".</summary>
    public int EarlierLines { get; init; }

    /// <summary>The customer pays by transfer: the screen shows this VietQR instead of the lines.</summary>
    public TransferQr? Transfer { get; init; }

    public static CustomerDisplayState Welcome(string storeName) => new(
        CustomerDisplayMode.Welcome,
        string.IsNullOrWhiteSpace(storeName) ? "Xin chào quý khách!" : storeName.Trim(),
        null,
        null,
        Array.Empty<CustomerDisplayLine>(),
        string.Empty,
        null,
        null,
        "Xin chào quý khách!",
        0,
        null);

    /// <summary>
    /// Shopping view of the cart. <paramref name="lastLine"/> is the line just scanned or changed (falls back to the
    /// last line); only the newest <paramref name="maxLines"/> lines are listed, newest last. The screen shows as many
    /// of them as fit its size.
    /// </summary>
    public static CustomerDisplayState FromCart(PosCart cart, string storeName, PosCartLine? lastLine = null, int maxLines = 40)
    {
        ArgumentNullException.ThrowIfNull(cart);
        if (cart.IsEmpty)
        {
            return Welcome(storeName);
        }

        var last = lastLine is not null && cart.Lines.Contains(lastLine) ? lastLine : cart.Lines[^1];
        var earlier = Math.Max(0, cart.Lines.Count - Math.Max(1, maxLines));
        var lines = cart.Lines
            .Skip(earlier)
            .Select(l => new CustomerDisplayLine(
                l.Name,
                $"{FormatQuantity(l.Quantity)}{(l.Product.IsBaseUnit ? "" : $" {l.Unit}")} × {Vnd.Format(l.UnitPrice)}"
                    + (l.PromotionDiscount > 0 ? $" · KM −{Vnd.Format(l.PromotionDiscount)}" : string.Empty),
                Vnd.Format(l.NetAmount)))
            .ToList();

        var discount = cart.TotalDiscount <= 0 ? null
            : cart.PromotionDiscountTotal > 0
                ? $"Tiết kiệm {Vnd.Format(cart.TotalDiscount)} (khuyến mãi {Vnd.Format(cart.PromotionDiscountTotal)})"
                : $"Tiết kiệm {Vnd.Format(cart.TotalDiscount)}";
        string? member = null;
        if (cart.Customer is { } customer)
        {
            member = cart.PointsToEarn > 0
                ? $"{customer.Name} · +{cart.PointsToEarn:#,0} điểm"
                : customer.Name;
        }

        return new CustomerDisplayState(
            CustomerDisplayMode.Shopping,
            string.IsNullOrWhiteSpace(storeName) ? "Xin chào quý khách!" : storeName.Trim(),
            last.Name,
            $"{FormatQuantity(last.Quantity)} {last.Unit} × {Vnd.Format(last.UnitPrice)} = {Vnd.Format(last.NetAmount)}"
                + (last.Promotion is { } promotion ? $" · KM: {promotion.Name}" : string.Empty),
            lines,
            $"{cart.Lines.Count} mặt hàng · SL {FormatQuantity(cart.TotalQuantity)}",
            discount,
            member,
            "Tổng tiền thanh toán",
            cart.Total,
            cart.OnAccountAmount <= 0 ? null
                : cart.AmountPaid > 0 ? $"Trả trước {Vnd.Format(cart.AmountPaid)} · Ghi nợ {Vnd.Format(cart.OnAccountAmount)}"
                : $"Ghi nợ {Vnd.Format(cart.OnAccountAmount)}")
        {
            EarlierLines = earlier,
        };
    }

    /// <summary>
    /// After checkout: what was paid and the change to hand back. <see cref="Lines"/> holds the payment summary
    /// (tổng tiền, khách đưa, tiền thừa, điểm) for the list area of the screen. A sale on account shows what was put on
    /// the customer's account and, when known, what they owe now (<paramref name="debtBalance"/>).
    /// </summary>
    public static CustomerDisplayState ThankYou(
        string storeName,
        decimal total,
        decimal paid,
        decimal change,
        int? pointsEarned = null,
        decimal onAccount = 0,
        decimal? debtBalance = null)
    {
        var summary = new List<CustomerDisplayLine> { new("Tổng tiền", string.Empty, Vnd.Format(total)) };
        if (change > 0)
        {
            summary.Add(new CustomerDisplayLine("Khách đưa", string.Empty, Vnd.Format(paid)));
            summary.Add(new CustomerDisplayLine("Tiền thừa", string.Empty, Vnd.Format(change)));
        }

        if (onAccount > 0)
        {
            if (paid > 0)
            {
                summary.Add(new CustomerDisplayLine("Đã trả", string.Empty, Vnd.Format(paid)));
            }

            summary.Add(new CustomerDisplayLine("Ghi nợ", string.Empty, Vnd.Format(onAccount)));
            if (debtBalance is { } debt)
            {
                summary.Add(new CustomerDisplayLine("Tổng nợ hiện tại", string.Empty, Vnd.Format(debt)));
            }
        }

        if (pointsEarned is > 0)
        {
            summary.Add(new CustomerDisplayLine("Điểm tích lũy", string.Empty, $"+{pointsEarned:#,0} điểm"));
        }

        var footer = (change, onAccount) switch
        {
            ( > 0, _) => $"Khách đưa {Vnd.Format(paid)} · Tiền thừa {Vnd.Format(change)}",
            (_, > 0) => $"Đã trả {Vnd.Format(paid)} · Ghi nợ {Vnd.Format(onAccount)}",
            _ => $"Đã thanh toán {Vnd.Format(total)}",
        };
        if (pointsEarned is > 0)
        {
            footer += $" · +{pointsEarned:#,0} điểm";
        }

        return new CustomerDisplayState(
            CustomerDisplayMode.ThankYou,
            "Cảm ơn quý khách – hẹn gặp lại!",
            null,
            null,
            summary,
            string.Empty,
            null,
            null,
            change > 0 ? "Tiền thừa trả khách" : onAccount > 0 ? "Ghi nợ" : "Đã thanh toán",
            change > 0 ? change : onAccount > 0 ? onAccount : total,
            footer);
    }

    /// <summary>1 → "1", 1,5 → "1,5", 0,125 → "0,125" (vi-VN decimal comma).</summary>
    public static string FormatQuantity(decimal quantity) =>
        quantity.ToString("#,0.###", Vnd.Culture);
}

/// <summary>One row of the customer screen's item list.</summary>
public sealed record CustomerDisplayLine(string Name, string Detail, string Amount);
