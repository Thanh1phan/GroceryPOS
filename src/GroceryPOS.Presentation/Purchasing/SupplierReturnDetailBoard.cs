using System.Text;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Purchasing;
using GroceryPOS.Presentation.Mvp;

namespace GroceryPOS.Presentation.Purchasing;

/// <summary>One returned line as the detail grid shows it, with the gap between the return price and its cost.</summary>
public sealed record SupplierReturnDetailRow(
    string ProductCode,
    string ProductName,
    string Unit,
    decimal Quantity,
    decimal UnitPrice,
    decimal Amount,
    decimal CostPrice,
    decimal CostValue,
    string Difference,
    Tone DifferenceTone);

/// <summary>
/// What the Chi tiết phiếu trả hàng NCC window shows for a <see cref="SupplierReturnDto"/>: how the return was settled
/// (cash back and / or debt offset), the slip's facts (times store-local), KPI cards, the lines with the gap between the
/// return price and the cost that left stock (red when the store returned below cost) and the slip as text to send to
/// the supplier. UI-free and tested; the window only lays it out.
/// </summary>
public sealed class SupplierReturnDetailBoard
{
    private readonly SupplierReturnDto _return;
    private readonly TimeSpan _storeOffset;

    public SupplierReturnDetailBoard(SupplierReturnDto supplierReturn, TimeSpan storeOffset)
    {
        _return = supplierReturn ?? throw new ArgumentNullException(nameof(supplierReturn));
        _storeOffset = storeOffset;
        Rows = supplierReturn.Lines.Select(ToRow).ToList();
    }

    public string Title => $"Phiếu trả hàng NCC {_return.Code}";

    public string Heading => $"{_return.Code} · {_return.SupplierName}";

    /// <summary>How the supplier settled the return, in one sentence.</summary>
    public (string Text, Tone Tone) Notice
    {
        get
        {
            var parts = new List<string>();
            if (_return.RefundAmount > 0)
            {
                parts.Add($"nhà cung cấp hoàn {Vnd.Format(_return.RefundAmount)}" + (string.IsNullOrWhiteSpace(_return.RefundMethodName) ? string.Empty : $" ({_return.RefundMethodName.ToLower(Vnd.Culture)})"));
            }

            if (_return.DebtOffset > 0)
            {
                parts.Add($"trừ {Vnd.Format(_return.DebtOffset)} vào công nợ phải trả");
            }

            return parts.Count == 0
                ? ("Đã xuất kho trả nhà cung cấp – không hoàn tiền, không trừ công nợ.", Tone.Warning)
                : ($"Đã xuất kho trả nhà cung cấp: {string.Join(", ", parts)}.", Tone.Success);
        }
    }

    public IReadOnlyList<SlipFact> Facts
    {
        get
        {
            var facts = new List<SlipFact>
            {
                new("Nhà cung cấp", _return.SupplierName),
                new("Ngày trả", SlipFormat.Time(_return.ReturnDate, _storeOffset)),
                new("Theo phiếu nhập", _return.GoodsReceiptCode ?? "Không theo phiếu nhập", _return.GoodsReceiptCode is null ? Tone.Muted : Tone.Normal),
                new("Lý do", _return.Reason),
            };
            if (!string.IsNullOrWhiteSpace(_return.Note))
            {
                facts.Add(new SlipFact("Ghi chú", _return.Note));
            }

            return facts;
        }
    }

    public IReadOnlyList<SlipStat> Stats
    {
        get
        {
            var gap = _return.CostDifference;
            return
            [
                new SlipStat("Giá trị hàng trả", Vnd.Format(_return.Total),
                    $"{SlipFormat.Count(_return.Lines.Count)} mặt hàng · SL {SlipFormat.Quantity(_return.Lines.Sum(l => l.BaseQuantity))}", Tone.Info),
                new SlipStat("NCC hoàn tiền", Vnd.Format(_return.RefundAmount),
                    _return.RefundAmount > 0 ? _return.RefundMethodName ?? "đã hoàn" : "không hoàn tiền",
                    _return.RefundAmount > 0 ? Tone.Success : Tone.Normal),
                new SlipStat("Trừ công nợ", Vnd.Format(_return.DebtOffset),
                    _return.DebtOffset > 0 ? "giảm nợ phải trả NCC" : "không trừ nợ",
                    _return.DebtOffset > 0 ? Tone.Success : Tone.Normal),
                new SlipStat("Chênh lệch giá vốn", SlipFormat.Signed(gap),
                    gap < 0 ? $"trả thấp hơn giá vốn {Vnd.Format(_return.CostValue)}" : $"giá vốn hàng xuất {Vnd.Format(_return.CostValue)}",
                    gap < 0 ? Tone.Danger : gap > 0 ? Tone.Success : Tone.Normal),
            ];
        }
    }

    public IReadOnlyList<SupplierReturnDetailRow> Rows { get; }

    /// <summary>Lines returned below the cost they left stock at.</summary>
    public int BelowCostLines => Rows.Count(r => r.DifferenceTone == Tone.Danger);

    /// <summary>Status line above the grid.</summary>
    public (string Text, Tone Tone) Summary
    {
        get
        {
            var text = $"{SlipFormat.Count(Rows.Count)} dòng hàng";
            return BelowCostLines > 0
                ? ($"{text} · {SlipFormat.Count(BelowCostLines)} dòng trả thấp hơn giá vốn – phần chênh lệch là lỗ của cửa hàng.", Tone.Warning)
                : (text + ".", Tone.Muted);
        }
    }

    /// <summary>The slip as plain text (Zalo / email to the supplier).</summary>
    public string ToText()
    {
        var text = new StringBuilder();
        text.Append("Phiếu trả hàng NCC ").AppendLine(Heading);
        foreach (var fact in Facts.Where(f => f.Caption != "Nhà cung cấp"))
        {
            text.Append(fact.Caption).Append(": ").AppendLine(fact.Value);
        }

        var number = 0;
        foreach (var line in _return.Lines)
        {
            text.Append(++number).Append(". ").Append(line.ProductCode).Append(" · ").Append(line.ProductName).Append(": ")
                .Append(SlipFormat.Quantity(line.Quantity)).Append(' ').Append(line.Unit);
            if (line.IsPack)
            {
                text.Append(" (= ").Append(SlipFormat.Quantity(line.BaseQuantity)).Append(' ').Append(line.BaseUnit).Append(')');
            }

            text.Append(" × ").Append(Vnd.Format(line.UnitPrice))
                .Append(" = ").AppendLine(Vnd.Format(line.Amount));
        }

        text.Append("Giá trị hàng trả ").Append(Vnd.Format(_return.Total));
        if (_return.RefundAmount > 0)
        {
            text.Append(" · NCC hoàn ").Append(Vnd.Format(_return.RefundAmount));
        }

        if (_return.DebtOffset > 0)
        {
            text.Append(" · Trừ công nợ ").Append(Vnd.Format(_return.DebtOffset));
        }

        return text.ToString();
    }

    private static SupplierReturnDetailRow ToRow(SupplierReturnLineDto line)
    {
        var gap = line.Amount - line.CostValue;
        return new SupplierReturnDetailRow(
            // Cost shown per unit returned (a thùng's cost next to a thùng's price); stock left at the cost per can.
            line.ProductCode, line.ProductName, line.UnitDisplay, line.Quantity, line.UnitPrice, line.Amount,
            line.IsPack ? Math.Round(line.CostPrice * line.UnitFactor, 0, MidpointRounding.AwayFromZero) : line.CostPrice,
            line.CostValue, SlipFormat.Signed(gap), gap < 0 ? Tone.Danger : Tone.Normal);
    }
}
