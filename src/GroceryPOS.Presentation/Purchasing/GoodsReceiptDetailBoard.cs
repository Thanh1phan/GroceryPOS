using System.Text;
using GroceryPOS.Application.Catalog;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Inventory;
using GroceryPOS.Application.Purchasing;
using GroceryPOS.Domain.Purchasing;
using GroceryPOS.Presentation.Mvp;

namespace GroceryPOS.Presentation.Purchasing;

/// <summary>One line of a goods receipt as the detail grid shows it, with the margin left by a new selling price.</summary>
public sealed record GoodsReceiptDetailRow(
    string ProductCode,
    string ProductName,
    string Unit,
    decimal Quantity,
    decimal UnitCost,
    decimal DiscountAmount,
    decimal AllocatedDiscount,
    decimal FinalAmount,
    decimal EffectiveUnitCost,
    decimal? NewSellPrice,
    string Margin,
    Tone MarginTone,
    string Lot = "");

/// <summary>
/// What the Chi tiết phiếu nhập window shows for a <see cref="GoodsReceiptDto"/>: status and what it means for stock and
/// supplier debt, the slip's facts (times store-local), KPI cards for the amounts, the lines with the margin each new
/// selling price leaves over the landed cost (red at a loss, amber when thin) and the whole slip as text to send to the
/// supplier for reconciliation. UI-free and tested; the window only lays it out.
/// </summary>
public sealed class GoodsReceiptDetailBoard
{
    private readonly GoodsReceiptDto _receipt;
    private readonly TimeSpan _storeOffset;

    public GoodsReceiptDetailBoard(GoodsReceiptDto receipt, TimeSpan storeOffset)
    {
        _receipt = receipt ?? throw new ArgumentNullException(nameof(receipt));
        _storeOffset = storeOffset;
        Rows = receipt.Lines.Select(ToRow).ToList();
    }

    public string Title => $"Phiếu nhập {_receipt.Code}";

    public string Heading => $"{_receipt.Code} · {_receipt.SupplierName}";

    public (string Text, Tone Tone) Status => (_receipt.StatusName, _receipt.Status switch
    {
        GoodsReceiptStatus.Completed => Tone.Success,
        GoodsReceiptStatus.Cancelled => Tone.Danger,
        _ => Tone.Info,
    });

    /// <summary>What the status means for stock and debt, in the tone to show it.</summary>
    public (string Text, Tone Tone) Notice => _receipt.Status switch
    {
        GoodsReceiptStatus.Cancelled =>
            ("Phiếu đã hủy – hàng không được cộng vào tồn kho và không ghi công nợ nhà cung cấp.", Tone.Danger),
        GoodsReceiptStatus.Completed when Debt > 0 =>
            ($"Đã nhập kho. Phiếu ghi nợ nhà cung cấp {Vnd.Format(Debt)} – theo dõi ở Công nợ NCC.", Tone.Warning),
        GoodsReceiptStatus.Completed =>
            ("Đã nhập kho và thanh toán đủ cho nhà cung cấp.", Tone.Success),
        _ => ("Phiếu nháp – chưa nhập kho, chưa ghi công nợ.", Tone.Info),
    };

    public IReadOnlyList<SlipFact> Facts
    {
        get
        {
            var facts = new List<SlipFact>
            {
                new("Nhà cung cấp", _receipt.SupplierName),
                new("Lập lúc", SlipFormat.Time(_receipt.ReceiptDate, _storeOffset)),
            };
            if (_receipt.CompletedAt is { } done)
            {
                facts.Add(new SlipFact("Nhập kho lúc", SlipFormat.Time(done, _storeOffset)));
            }

            if (!string.IsNullOrWhiteSpace(_receipt.SupplierInvoiceNo))
            {
                facts.Add(new SlipFact("Hóa đơn NCC", _receipt.SupplierInvoiceNo));
            }

            if (_receipt.Status == GoodsReceiptStatus.Cancelled)
            {
                facts.Add(new SlipFact("Lý do hủy", string.IsNullOrWhiteSpace(_receipt.CancelReason) ? "(không ghi)" : _receipt.CancelReason, Tone.Danger));
            }

            if (!string.IsNullOrWhiteSpace(_receipt.Note))
            {
                facts.Add(new SlipFact("Ghi chú", _receipt.Note));
            }

            return facts;
        }
    }

    /// <summary>Debt this slip put on the supplier's account (nothing unless it was posted).</summary>
    public decimal Debt => _receipt.Status == GoodsReceiptStatus.Completed ? _receipt.DebtAmount : 0;

    public IReadOnlyList<SlipStat> Stats
    {
        get
        {
            var discount = _receipt.Subtotal - _receipt.Total;
            var totalNote = discount > 0
                ? $"tiền hàng {Vnd.Format(_receipt.Subtotal)} · CK {Vnd.Format(discount)}"
                : "không chiết khấu";
            var paidNote = _receipt.Total > 0 && _receipt.PaidAmount > 0
                ? $"{Percent(_receipt.PaidAmount / _receipt.Total * 100m)} tổng tiền"
                : "chưa trả";
            var debtNote = _receipt.Status switch
            {
                GoodsReceiptStatus.Cancelled => "phiếu đã hủy",
                GoodsReceiptStatus.Completed when Debt > 0 => "cộng vào công nợ NCC",
                GoodsReceiptStatus.Completed => "không còn nợ",
                _ => "chưa nhập kho",
            };
            var priced = PriceChanges;
            var linesNote = $"tổng SL {SlipFormat.Quantity(_receipt.Lines.Sum(l => l.Quantity))}"
                + (priced > 0 ? $" · {SlipFormat.Count(priced)} đổi giá bán" : string.Empty);

            return
            [
                new SlipStat("Tổng tiền phiếu", Vnd.Format(_receipt.Total), totalNote, Tone.Info),
                new SlipStat("Đã trả", Vnd.Format(_receipt.PaidAmount), paidNote, _receipt.PaidAmount > 0 ? Tone.Success : Tone.Normal),
                new SlipStat("Ghi nợ", Vnd.Format(Debt), debtNote, Debt > 0 ? Tone.Warning : Tone.Normal),
                new SlipStat("Mặt hàng", SlipFormat.Count(_receipt.Lines.Count), linesNote, Tone.Normal),
            ];
        }
    }

    public IReadOnlyList<GoodsReceiptDetailRow> Rows { get; }

    /// <summary>Lines that set a new selling price.</summary>
    public int PriceChanges => _receipt.Lines.Count(l => l.NewSellPrice is not null);

    /// <summary>Lines whose new selling price is at or below the landed cost.</summary>
    public int LossLines => Rows.Count(r => r.MarginTone == Tone.Danger);

    /// <summary>Status line above the grid; warns when a new selling price sells at a loss.</summary>
    public (string Text, Tone Tone) Summary
    {
        get
        {
            var text = $"{SlipFormat.Count(Rows.Count)} dòng hàng";
            if (PriceChanges > 0)
            {
                text += $" · {SlipFormat.Count(PriceChanges)} dòng đặt giá bán mới (lãi gộp tính trên giá thực sau chiết khấu)";
            }

            return LossLines > 0
                ? ($"{text} · {SlipFormat.Count(LossLines)} dòng có giá bán mới không cao hơn giá thực – kiểm tra lại giá bán.", Tone.Danger)
                : (text + ".", Tone.Muted);
        }
    }

    /// <summary>The slip as plain text (Zalo / email to the supplier for reconciliation).</summary>
    public string ToText()
    {
        var text = new StringBuilder();
        text.Append("Phiếu nhập ").Append(Heading).Append(" (").Append(_receipt.StatusName).AppendLine(")");
        foreach (var fact in Facts.Where(f => f.Caption != "Nhà cung cấp"))
        {
            text.Append(fact.Caption).Append(": ").AppendLine(fact.Value);
        }

        var number = 0;
        foreach (var line in _receipt.Lines)
        {
            text.Append(++number).Append(". ").Append(line.ProductCode).Append(" · ").Append(line.ProductName).Append(": ")
                .Append(SlipFormat.Quantity(line.Quantity)).Append(' ').Append(line.Unit);
            if (line.IsPack)
            {
                text.Append(" (= ").Append(SlipFormat.Quantity(line.BaseQuantity)).Append(' ').Append(line.BaseUnit).Append(')');
            }

            text.Append(" × ").Append(Vnd.Format(line.UnitCost));
            var lineDiscount = line.DiscountAmount;
            if (lineDiscount > 0)
            {
                text.Append(" − CK ").Append(Vnd.Format(lineDiscount));
            }

            text.Append(" = ").Append(Vnd.Format(line.FinalAmount + line.AllocatedDiscount));
            if (LotText(line) is { Length: > 0 } lot)
            {
                text.Append(" (").Append(lot).Append(')');
            }

            text.AppendLine();
        }

        text.Append("Tiền hàng ").Append(Vnd.Format(_receipt.Subtotal));
        if (_receipt.DiscountAmount > 0)
        {
            text.Append(" · CK phiếu ").Append(Vnd.Format(_receipt.DiscountAmount));
        }

        text.Append(" · Tổng ").AppendLine(Vnd.Format(_receipt.Total));
        text.Append("Đã trả ").Append(Vnd.Format(_receipt.PaidAmount)).Append(" · Ghi nợ ").Append(Vnd.Format(Debt));
        return text.ToString();
    }

    private static GoodsReceiptDetailRow ToRow(GoodsReceiptLineDto line)
    {
        var (margin, tone) = line.NewSellPrice is { } sell
            ? MarginOf(line.EffectiveBaseUnitCost, sell) // the new selling price is the base unit's
            : (string.Empty, Tone.Normal);
        return new GoodsReceiptDetailRow(
            line.ProductCode, line.ProductName, line.UnitDisplay, line.Quantity, line.UnitCost, line.DiscountAmount,
            line.AllocatedDiscount, line.FinalAmount, line.EffectiveUnitCost, line.NewSellPrice, margin, tone, LotText(line));
    }

    /// <summary>"A123 · HSD 15/01/2027" (số lô, hạn sử dụng); empty for a line without either.</summary>
    public static string LotText(GoodsReceiptLineDto line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return string.Join(" · ", new[] { line.LotNumber, line.ExpiryDate is { } e ? $"HSD {ExpiryDateText.Format(e)}" : null }.Where(s => s is not null));
    }

    private static (string Text, Tone Tone) MarginOf(decimal cost, decimal sell)
    {
        var margin = PriceMargin.Of(cost, sell);
        var text = margin.PercentOfSellPrice is { } p
            ? $"{SlipFormat.Signed(margin.Amount)} ({p.ToString("0.0", Vnd.Culture)} %)"
            : "–";
        return (text, SlipFormat.ToneOf(margin.Tone));
    }

    private static string Percent(decimal value) =>
        Math.Round(value, 1, MidpointRounding.AwayFromZero).ToString("0.#", Vnd.Culture) + " %";
}
