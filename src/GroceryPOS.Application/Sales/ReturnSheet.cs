using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Application.Sales;

/// <summary>One invoice line on the return screen with what the cashier picked to take back.</summary>
public sealed class ReturnSheetLine
{
    internal ReturnSheetLine(ReturnableLineDto line)
    {
        Line = line;
    }

    public ReturnableLineDto Line { get; }

    public int SaleLineId => Line.SaleLineId;

    /// <summary>Quantity to return (0 = not returned), in <see cref="ReturnUnit"/>.</summary>
    public decimal Quantity { get; internal set; }

    /// <summary>
    /// True when single base units are returned from a line sold by the pack (3 lon from a thùng of 24); only possible
    /// when <see cref="ReturnableLineDto.CanReturnInBaseUnit"/>.
    /// </summary>
    public bool InBaseUnit { get; internal set; }

    /// <summary>True = goods go back on the shelf; false = damaged/expired, written off.</summary>
    public bool Restock { get; internal set; } = true;

    public bool IsSelected => Quantity > 0;

    /// <summary>Unit the picked quantity is counted in ("lon" when returning single cans, otherwise the unit sold).</summary>
    public string ReturnUnit => InBaseUnit ? Line.BaseUnit! : Line.Unit;

    /// <summary>The picked quantity in base units: what goes back into stock.</summary>
    public decimal BaseQuantity => InBaseUnit ? Quantity : ProductUnit.ToBaseQuantity(Quantity, Line.UnitFactor);

    /// <summary>What may still be returned, in <see cref="ReturnUnit"/>.</summary>
    public decimal MaxQuantity => InBaseUnit ? Line.RemainingBaseQuantity : Line.RemainingQuantity;

    /// <summary>What happens to the goods, as shown in the grid.</summary>
    public string HandlingText => !IsSelected ? string.Empty : Restock ? "Nhập lại kho" : "Hủy hàng (hỏng)";

    /// <summary>Nothing left to return on this line (returned earlier).</summary>
    public bool IsExhausted => Line.RemainingBaseQuantity <= 0;

    /// <summary>"Đã trả" column: "1 thùng 5 lon" for a case line, the quantity in the unit sold otherwise.</summary>
    public string ReturnedText => ReturnQuantityText.Of(Line, Line.ReturnedBaseQuantity);

    /// <summary>What is still returnable, e.g. "19 lon" or "1 thùng 5 lon".</summary>
    public string RemainingText => ReturnQuantityText.Of(Line, Line.RemainingBaseQuantity);

    /// <summary>
    /// Refund for <see cref="Quantity"/>, computed exactly as <c>SaleLine.RefundForBase</c>: the share of the line's final
    /// amount by base units, and returning the last remaining units refunds whatever is left to the đồng.
    /// </summary>
    public decimal Refund
    {
        get
        {
            var baseQuantity = BaseQuantity;
            if (baseQuantity <= 0 || Line.SoldBaseQuantity <= 0)
            {
                return 0;
            }

            if (baseQuantity >= Line.RemainingBaseQuantity)
            {
                return Line.RemainingRefund;
            }

            return Math.Min(Line.RemainingRefund, Money.Round(Line.FinalAmount * baseQuantity / Line.SoldBaseQuantity));
        }
    }
}

/// <summary>Quantities of a line sold by the pack written as packs and loose base units ("1 thùng 5 lon").</summary>
public static class ReturnQuantityText
{
    public static string Of(ReturnableLineDto line, decimal baseQuantity)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (baseQuantity <= 0)
        {
            return "0";
        }

        if (!line.CanReturnInBaseUnit)
        {
            return Qty(line.UnitFactor == 1 ? baseQuantity : baseQuantity / line.UnitFactor);
        }

        var packs = Math.Floor(baseQuantity / line.UnitFactor);
        var loose = baseQuantity - (packs * line.UnitFactor);
        var parts = new List<string>(2);
        if (packs > 0)
        {
            parts.Add($"{Qty(packs)} {line.Unit}");
        }

        if (loose > 0)
        {
            parts.Add($"{Qty(loose)} {line.BaseUnit}");
        }

        return string.Join(" ", parts);
    }

    private static string Qty(decimal value) => Math.Round(value, SaleLine.QuantityDecimals).ToString("#,0.###", Vnd.Culture);
}

/// <summary>
/// UI-free state of the customer return screen (phiếu trả hàng): quantities picked per invoice line, restock or
/// write-off per line, reason, refund method, the refund and loyalty preview and the blocker that keeps "Hoàn tiền"
/// disabled. Mirrors the domain rules of <c>SaleReturn.Create</c> so the cashier sees the exact refund before
/// submitting; <see cref="BuildRequest"/> produces the <see cref="CreateReturnRequest"/>.
/// </summary>
public sealed class ReturnSheet
{
    /// <summary>One-click reasons offered next to the reason box.</summary>
    public static readonly IReadOnlyList<string> QuickReasons =
    [
        "Hàng lỗi / hư hỏng",
        "Hàng hết hạn sử dụng",
        "Khách đổi ý",
        "Bán nhầm hàng",
        "Tính tiền sai",
    ];

    private readonly List<ReturnSheetLine> _lines;

    public ReturnSheet(ReturnableSaleDto sale)
    {
        ArgumentNullException.ThrowIfNull(sale);
        Sale = sale;
        _lines = sale.Lines.Select(l => new ReturnSheetLine(l)).ToList();
    }

    /// <summary>Raised whenever a quantity, restock flag, reason or refund method changes.</summary>
    public event EventHandler? Changed;

    public ReturnableSaleDto Sale { get; }

    public IReadOnlyList<ReturnSheetLine> Lines => _lines;

    public string? Reason { get; private set; }

    public PaymentMethod RefundMethod { get; private set; } = PaymentMethod.Cash;

    /// <summary>Whether anything on the invoice may still be returned by this user.</summary>
    public bool CanReturnAnything => Sale.CanReturn && !Sale.IsFullyReturned;

    public IEnumerable<ReturnSheetLine> SelectedLines => _lines.Where(l => l.IsSelected);

    public int SelectedLineCount => _lines.Count(l => l.IsSelected);

    public decimal SelectedQuantity => _lines.Sum(l => l.Quantity);

    /// <summary>Money handed back to the customer for the current selection.</summary>
    public decimal RefundTotal => _lines.Sum(l => l.Refund);

    /// <summary>Refund of lines whose goods are written off (not restocked).</summary>
    public decimal WrittenOffRefund => _lines.Where(l => l.IsSelected && !l.Restock).Sum(l => l.Refund);

    /// <summary>Whether this return takes back everything still left on the invoice.</summary>
    public bool ReturnsEverythingLeft =>
        _lines.Any(l => l.IsSelected) && _lines.All(l => l.BaseQuantity >= l.Line.RemainingBaseQuantity);

    /// <summary>Loyalty points this return will take back from the member (same rule as <c>Sale.RegisterReturn</c>).</summary>
    public int PointsToReverse
    {
        get
        {
            if (Sale.CustomerId is null || SelectedLineCount == 0)
            {
                return 0;
            }

            var refunded = Sale.RefundedTotal + RefundTotal;
            var target = ReturnsEverythingLeft || Sale.Total == 0
                ? Sale.PointsEarned
                : (int)Math.Floor(Sale.PointsEarned * refunded / Sale.Total);
            return Math.Max(0, target - Sale.PointsReversed);
        }
    }

    /// <summary>Points redeemed on the invoice that are given back – only when the whole invoice comes back.</summary>
    public int PointsToRestore =>
        Sale.CustomerId is not null && ReturnsEverythingLeft && !Sale.RedeemedPointsRestored ? Sale.PointsRedeemed : 0;

    /// <summary>Why the return cannot be made yet, or null when it can.</summary>
    public string? Blocker
    {
        get
        {
            if (Sale.IsFullyReturned)
            {
                return "Hóa đơn đã được trả hết hàng.";
            }

            if (!Sale.CanReturn)
            {
                return "Hóa đơn đã quá hạn đổi trả. Vui lòng nhờ quản lý thực hiện.";
            }

            if (SelectedLineCount == 0)
            {
                return "Chọn sản phẩm và số lượng khách trả.";
            }

            if (Reason is null)
            {
                return "Vui lòng nhập lý do trả hàng.";
            }

            return null;
        }
    }

    public bool CanSubmit => Blocker is null;

    public ReturnSheetLine LineOf(int saleLineId) =>
        _lines.FirstOrDefault(l => l.SaleLineId == saleLineId)
        ?? throw new ArgumentOutOfRangeException(nameof(saleLineId), saleLineId, "Dòng hàng không thuộc hóa đơn này.");

    /// <summary>
    /// Sets the quantity to return in the line's current unit, rounded like sale quantities and clamped to 0…remaining.
    /// On a line sold by the pack whose base unit is known, a pick that is not a whole number of packs (½ thùng, or more
    /// than the whole packs left) is shown in the base unit instead (12 lon), so stock and refund stay exact.
    /// </summary>
    public void SetQuantity(int saleLineId, decimal quantity)
    {
        var line = LineOf(saleLineId);
        var rounded = Math.Round(quantity, SaleLine.QuantityDecimals, MidpointRounding.AwayFromZero);
        if (!line.Line.CanReturnInBaseUnit)
        {
            line.InBaseUnit = false;
            line.Quantity = Math.Clamp(rounded, 0, Math.Max(0, line.Line.RemainingQuantity));
            OnChanged();
            return;
        }

        var baseQuantity = rounded <= 0
            ? 0
            : line.InBaseUnit ? rounded : ProductUnit.ToBaseQuantity(rounded, line.Line.UnitFactor);
        Pick(line, baseQuantity, preferPacks: !line.InBaseUnit);
        OnChanged();
    }

    /// <summary>+1 / −1 for the stepper buttons, in the line's current unit (fractions are kept, e.g. 1,5 kg − 1 = 0,5 kg).</summary>
    public void Step(int saleLineId, int delta) => SetQuantity(saleLineId, LineOf(saleLineId).Quantity + delta);

    /// <summary>Takes back everything left on the line, or nothing when it is already fully picked.</summary>
    public void ToggleLine(int saleLineId)
    {
        var line = LineOf(saleLineId);
        if (line.IsSelected && line.BaseQuantity >= line.Line.RemainingBaseQuantity)
        {
            line.Quantity = 0;
            OnChanged();
            return;
        }

        PickAll(line);
        OnChanged();
    }

    /// <summary>
    /// Ctrl+U on a line sold by the pack: switches the pick between the unit sold (thùng) and single base units (lon).
    /// The goods picked stay the same where whole packs allow (24 lon → 1 thùng); loose units that do not make a whole
    /// pack are dropped with a note. Returns the note for the status line, or null.
    /// </summary>
    public string? ToggleUnit(int saleLineId)
    {
        var line = LineOf(saleLineId);
        if (!line.Line.CanReturnInBaseUnit)
        {
            return $"\"{line.Line.ProductName}\" bán theo {line.Line.Unit}, không có đơn vị lẻ để đổi.";
        }

        var factor = line.Line.UnitFactor;
        if (!line.InBaseUnit)
        {
            var baseQuantity = line.BaseQuantity;
            line.InBaseUnit = true;
            line.Quantity = baseQuantity;
            OnChanged();
            return null;
        }

        if (line.Line.RemainingBaseQuantity < factor)
        {
            return $"Chỉ còn trả được {Qty(line.Line.RemainingBaseQuantity)} {line.Line.BaseUnit}, chưa đủ 1 {line.Line.Unit}.";
        }

        var packs = Math.Floor(line.Quantity / factor);
        var dropped = line.Quantity - (packs * factor);
        line.InBaseUnit = false;
        line.Quantity = packs;
        OnChanged();
        return dropped > 0
            ? $"Đã đổi sang {line.Line.Unit}: {Qty(packs)} {line.Line.Unit}, bỏ {Qty(dropped)} {line.Line.BaseUnit} lẻ chưa đủ 1 {line.Line.Unit}."
            : null;
    }

    public void SetRestock(int saleLineId, bool restock)
    {
        LineOf(saleLineId).Restock = restock;
        OnChanged();
    }

    /// <summary>Picks every remaining unit of every line (trả cả hóa đơn).</summary>
    public void ReturnAll()
    {
        foreach (var line in _lines)
        {
            PickAll(line);
        }

        OnChanged();
    }

    /// <summary>Clears every picked quantity (keeps reason and refund method).</summary>
    public void Clear()
    {
        foreach (var line in _lines)
        {
            line.Quantity = 0;
        }

        OnChanged();
    }

    /// <summary>
    /// Carries the cashier's work over from <paramref name="previous"/> (an older copy of the same invoice, e.g. before a
    /// reload): picked quantities clamped to what is still returnable now, restock flags, reason and refund method.
    /// Returns how many picked lines had to be reduced because another return took the units meanwhile.
    /// </summary>
    public int CopySelectionFrom(ReturnSheet previous)
    {
        ArgumentNullException.ThrowIfNull(previous);
        if (previous.Sale.SaleId != Sale.SaleId)
        {
            throw new ArgumentException("Phiếu trả cũ thuộc hóa đơn khác.", nameof(previous));
        }

        var reduced = 0;
        foreach (var old in previous._lines.Where(l => l.IsSelected))
        {
            if (_lines.FirstOrDefault(l => l.SaleLineId == old.SaleLineId) is not { } line)
            {
                reduced++;
                continue;
            }

            if (line.Line.CanReturnInBaseUnit)
            {
                line.InBaseUnit = old.InBaseUnit;
                Pick(line, old.BaseQuantity, preferPacks: !old.InBaseUnit);
            }
            else
            {
                line.InBaseUnit = false;
                line.Quantity = Math.Clamp(old.Quantity, 0, Math.Max(0, line.Line.RemainingQuantity));
            }

            line.Restock = old.Restock;
            if (line.BaseQuantity < old.BaseQuantity)
            {
                reduced++;
            }
        }

        Reason = previous.Reason;
        RefundMethod = previous.RefundMethod;
        OnChanged();
        return reduced;
    }

    public void SetReason(string? reason)
    {
        Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        OnChanged();
    }

    /// <summary>Refunds are paid in cash from the drawer or by bank transfer.</summary>
    public void SetRefundMethod(PaymentMethod method)
    {
        if (method is not (PaymentMethod.Cash or PaymentMethod.BankTransfer))
        {
            throw new ArgumentOutOfRangeException(nameof(method), method, "Chỉ hoàn tiền bằng tiền mặt hoặc chuyển khoản.");
        }

        RefundMethod = method;
        OnChanged();
    }

    /// <summary>Short summary for the confirmation prompt, e.g. "Hoàn 35.000 ₫ tiền mặt cho 1 sản phẩm".</summary>
    public string Summary =>
        $"Hoàn {Vnd.Format(RefundTotal)} {(RefundMethod == PaymentMethod.Cash ? "tiền mặt" : "chuyển khoản")} cho {SelectedLineCount} sản phẩm";

    /// <summary>The request for <see cref="IReturnService.CreateAsync"/>, or the blocker as a validation error.</summary>
    public Result<CreateReturnRequest> BuildRequest()
    {
        if (Blocker is { } blocker)
        {
            return Error.Validation(blocker);
        }

        return new CreateReturnRequest(
            Sale.SaleId,
            SelectedLines.Select(l => new ReturnLineInput(l.SaleLineId, l.Quantity, l.Restock, l.InBaseUnit)).ToList(),
            Reason!,
            RefundMethod);
    }

    /// <summary>Everything left on the line: whole packs stay in packs, otherwise the base unit.</summary>
    private static void PickAll(ReturnSheetLine line)
    {
        if (line.Line.CanReturnInBaseUnit)
        {
            Pick(line, line.Line.RemainingBaseQuantity, preferPacks: !line.InBaseUnit);
        }
        else
        {
            line.Quantity = Math.Max(0, line.Line.RemainingQuantity);
        }
    }

    /// <summary>
    /// Picks <paramref name="baseQuantity"/> base units (clamped to what is left) on a line that can be returned in its
    /// base unit: in packs when asked and the amount is whole packs, otherwise in the base unit.
    /// </summary>
    private static void Pick(ReturnSheetLine line, decimal baseQuantity, bool preferPacks)
    {
        var factor = line.Line.UnitFactor;
        var clamped = Math.Clamp(baseQuantity, 0, Math.Max(0, line.Line.RemainingBaseQuantity));
        if (clamped == 0)
        {
            line.Quantity = 0;
            return;
        }

        if (preferPacks && clamped % factor == 0)
        {
            line.InBaseUnit = false;
            line.Quantity = clamped / factor;
        }
        else
        {
            line.InBaseUnit = true;
            line.Quantity = clamped;
        }
    }

    private static string Qty(decimal value) => value.ToString("#,0.###", Vnd.Culture);

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
