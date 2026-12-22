using GroceryPOS.Application.Purchasing;
using GroceryPOS.Domain.Purchasing;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Purchasing;

namespace GroceryPOS.Presentation.Tests;

public sealed class GoodsReceiptDetailBoardTests
{
    private static readonly TimeSpan Vn = TimeSpan.FromHours(7);

    private static GoodsReceiptLineDto Line(string code, decimal qty, decimal cost, decimal lineDiscount, decimal allocated, decimal? newSell)
    {
        var net = qty * cost - lineDiscount;
        var final = net - allocated;
        return new GoodsReceiptLineDto(1, code, $"Hàng {code}", "thùng", qty, cost, lineDiscount, allocated, final, Math.Round(final / qty), newSell);
    }

    private static GoodsReceiptDto Receipt(
        GoodsReceiptStatus status = GoodsReceiptStatus.Completed,
        decimal discount = 10_000,
        decimal paid = 500_000,
        string? invoice = "HD-889",
        string? note = null,
        string? cancelReason = null,
        params GoodsReceiptLineDto[] lines)
    {
        lines = lines.Length > 0 ? lines : [Line("SP01", 10, 100_000, 0, 10_000, 105_000), Line("SP02", 2, 50_000, 5_000, 0, null)];
        var subtotal = lines.Sum(l => l.FinalAmount + l.AllocatedDiscount);
        var total = subtotal - discount;
        return new GoodsReceiptDto(
            7, "PN0007", status, status switch
            {
                GoodsReceiptStatus.Completed => "Đã nhập kho",
                GoodsReceiptStatus.Cancelled => "Đã hủy",
                _ => "Nháp",
            },
            new DateTimeOffset(2026, 12, 9, 1, 30, 0, TimeSpan.Zero), 3, "NPP Minh Phát", invoice, note,
            subtotal, discount, total, paid, Math.Max(0, total - paid),
            status == GoodsReceiptStatus.Completed ? new DateTimeOffset(2026, 12, 9, 2, 0, 0, TimeSpan.Zero) : null,
            cancelReason, lines);
    }

    private static string N(string text) => text.Replace(' ', ' ');

    [Fact]
    public void A_posted_receipt_with_debt_says_so_and_shows_store_local_times()
    {
        var board = new GoodsReceiptDetailBoard(Receipt(), Vn);

        Assert.Equal("Phiếu nhập PN0007", board.Title);
        Assert.Equal("PN0007 · NPP Minh Phát", board.Heading);
        Assert.Equal(("Đã nhập kho", Tone.Success), board.Status);
        Assert.Equal(Tone.Warning, board.Notice.Tone);
        Assert.Equal("Đã nhập kho. Phiếu ghi nợ nhà cung cấp 585.000 ₫ – theo dõi ở Công nợ NCC.", N(board.Notice.Text));
        Assert.Equal(
            ["Nhà cung cấp: NPP Minh Phát", "Lập lúc: 08:30 09/12/2026", "Nhập kho lúc: 09:00 09/12/2026", "Hóa đơn NCC: HD-889"],
            board.Facts.Select(f => $"{f.Caption}: {f.Value}"));
        Assert.Equal(585_000, board.Debt);
    }

    [Fact]
    public void Stats_explain_the_amounts()
    {
        var board = new GoodsReceiptDetailBoard(Receipt(), Vn);
        var stats = board.Stats;

        Assert.Equal(["Tổng tiền phiếu", "Đã trả", "Ghi nợ", "Mặt hàng"], stats.Select(s => s.Caption));
        Assert.Equal("1.085.000 ₫", N(stats[0].Value));
        Assert.Equal("tiền hàng 1.095.000 ₫ · CK 10.000 ₫", N(stats[0].Note));
        Assert.Equal("46,1 % tổng tiền", N(stats[1].Note));
        Assert.Equal((Tone.Warning, "cộng vào công nợ NCC"), (stats[2].Tone, stats[2].Note));
        Assert.Equal(("2", "tổng SL 12 · 1 đổi giá bán"), (stats[3].Value, stats[3].Note));
    }

    [Fact]
    public void A_cancelled_receipt_puts_no_debt_and_shows_the_reason_in_red()
    {
        var board = new GoodsReceiptDetailBoard(Receipt(GoodsReceiptStatus.Cancelled, cancelReason: "Giao sai hàng"), Vn);

        Assert.Equal(Tone.Danger, board.Status.Tone);
        Assert.Equal(Tone.Danger, board.Notice.Tone);
        Assert.StartsWith("Phiếu đã hủy", board.Notice.Text);
        Assert.Equal(0, board.Debt);
        Assert.Equal(("0 ₫", "phiếu đã hủy"), (N(board.Stats[2].Value), board.Stats[2].Note));
        Assert.Contains(board.Facts, f => f is { Caption: "Lý do hủy", Value: "Giao sai hàng", Tone: Tone.Danger });
        Assert.DoesNotContain(board.Facts, f => f.Caption == "Nhập kho lúc");
    }

    [Fact]
    public void A_fully_paid_receipt_is_green_and_has_no_debt_note()
    {
        var board = new GoodsReceiptDetailBoard(Receipt(discount: 0, paid: 1_095_000, invoice: null, note: "Giao buổi sáng"), Vn);

        Assert.Equal(("Đã nhập kho và thanh toán đủ cho nhà cung cấp.", Tone.Success), board.Notice);
        Assert.Equal("không chiết khấu", board.Stats[0].Note);
        Assert.Equal("không còn nợ", board.Stats[2].Note);
        Assert.DoesNotContain(board.Facts, f => f.Caption == "Hóa đơn NCC");
        Assert.Equal("Giao buổi sáng", board.Facts[^1].Value);
    }

    [Fact]
    public void Rows_show_the_margin_of_a_new_selling_price_over_the_landed_cost()
    {
        var board = new GoodsReceiptDetailBoard(
            Receipt(lines: [Line("A", 10, 100_000, 0, 10_000, 120_000), Line("B", 10, 100_000, 0, 0, 102_000), Line("C", 1, 50_000, 0, 0, 50_000), Line("D", 1, 10_000, 0, 0, null)]),
            Vn);

        Assert.Equal(("+21.000 ₫ (17,5 %)", Tone.Normal), (N(board.Rows[0].Margin), board.Rows[0].MarginTone));
        Assert.Equal(Tone.Warning, board.Rows[1].MarginTone);
        Assert.Equal(Tone.Danger, board.Rows[2].MarginTone);
        Assert.Equal((string.Empty, Tone.Normal), (board.Rows[3].Margin, board.Rows[3].MarginTone));
        Assert.Equal(1, board.LossLines);
        Assert.Equal(Tone.Danger, board.Summary.Tone);
        Assert.Contains("1 dòng có giá bán mới không cao hơn giá thực", board.Summary.Text);
    }

    [Fact]
    public void Summary_is_muted_without_loss_lines()
    {
        var board = new GoodsReceiptDetailBoard(Receipt(), Vn);

        Assert.Equal(Tone.Muted, board.Summary.Tone);
        Assert.Equal("2 dòng hàng · 1 dòng đặt giá bán mới (lãi gộp tính trên giá thực sau chiết khấu).", board.Summary.Text);
    }

    [Fact]
    public void The_slip_as_text_lists_lines_and_amounts()
    {
        var text = N(new GoodsReceiptDetailBoard(Receipt(), Vn).ToText());

        Assert.StartsWith("Phiếu nhập PN0007 · NPP Minh Phát (Đã nhập kho)", text);
        Assert.Contains("Hóa đơn NCC: HD-889", text);
        Assert.Contains("1. SP01 · Hàng SP01: 10 thùng × 100.000 ₫ = 1.000.000 ₫", text);
        Assert.Contains("2. SP02 · Hàng SP02: 2 thùng × 50.000 ₫ − CK 5.000 ₫ = 95.000 ₫", text);
        Assert.Contains("Tiền hàng 1.095.000 ₫ · CK phiếu 10.000 ₫ · Tổng 1.085.000 ₫", text);
        Assert.EndsWith("Đã trả 500.000 ₫ · Ghi nợ 585.000 ₫", text);
    }
}

public sealed class GoodsReceiptDetailBoardUnitTests
{
    [Fact]
    public void A_case_line_shows_its_size_and_judges_the_new_price_per_can()
    {
        // 2 thùng × 264.000 ₫ = 11.000 ₫ per can; new shelf price 15.000 ₫ per can.
        var line = new GoodsReceiptLineDto(1, "BIA01", "Bia Tiger", "thùng", 2, 264_000, 0, 0, 528_000, 264_000, 15_000, 24, "lon");
        var receipt = new GoodsReceiptDto(
            7, "PN0007", GoodsReceiptStatus.Draft, "Phiếu tạm", DateTimeOffset.UnixEpoch, 3, "NPP", null, null,
            528_000, 0, 528_000, 0, 528_000, null, null, [line]);

        var board = new GoodsReceiptDetailBoard(receipt, TimeSpan.FromHours(7));

        var row = Assert.Single(board.Rows);
        Assert.Equal("thùng (24 lon)", row.Unit);
        Assert.Equal(("+4.000 ₫ (26,7 %)", Tone.Normal), (row.Margin.Replace('\u00A0', ' '), row.MarginTone));
        Assert.Contains("1. BIA01 · Bia Tiger: 2 thùng (= 48 lon) × 264.000 ₫ = 528.000 ₫", board.ToText().Replace('\u00A0', ' '));
    }
}

public sealed class SupplierReturnDetailBoardTests
{
    private static readonly TimeSpan Vn = TimeSpan.FromHours(7);

    private static SupplierReturnDto Return(decimal refund, decimal offset, string? receiptCode = "PN0007", string? note = null, params SupplierReturnLineDto[] lines)
    {
        lines = lines.Length > 0
            ? lines
            : [new SupplierReturnLineDto(1, "SP01", "Sữa hộp", "hộp", 4, 10_000, 40_000, 9_000, 36_000), new SupplierReturnLineDto(2, "SP02", "Bánh quy", "gói", 2, 5_000, 10_000, 6_000, 12_000)];
        var total = lines.Sum(l => l.Amount);
        var cost = lines.Sum(l => l.CostValue);
        return new SupplierReturnDto(
            3, "TN0003", new DateTimeOffset(2026, 12, 10, 3, 5, 0, TimeSpan.Zero), 3, "NPP Minh Phát", receiptCode,
            "Hàng cận date", note, total, refund, refund > 0 ? "Tiền mặt" : null, offset, cost, total - cost, lines);
    }

    private static string N(string text) => text.Replace(' ', ' ');

    [Fact]
    public void Notice_tells_how_the_return_was_settled()
    {
        Assert.Equal(
            ("Đã xuất kho trả nhà cung cấp: nhà cung cấp hoàn 20.000 ₫ (tiền mặt), trừ 30.000 ₫ vào công nợ phải trả.", Tone.Success),
            (N(new SupplierReturnDetailBoard(Return(20_000, 30_000), Vn).Notice.Text), Tone.Success));
        Assert.Equal(Tone.Warning, new SupplierReturnDetailBoard(Return(0, 0), Vn).Notice.Tone);
    }

    [Fact]
    public void Facts_use_store_time_and_mark_a_return_without_receipt()
    {
        var board = new SupplierReturnDetailBoard(Return(0, 50_000, receiptCode: null, note: "Hẹn đổi tuần sau"), Vn);

        Assert.Equal("Phiếu trả hàng NCC TN0003", board.Title);
        Assert.Equal("10:05 10/12/2026", board.Facts.Single(f => f.Caption == "Ngày trả").Value);
        Assert.Contains(board.Facts, f => f is { Caption: "Theo phiếu nhập", Value: "Không theo phiếu nhập", Tone: Tone.Muted });
        Assert.Equal(("Ghi chú", "Hẹn đổi tuần sau"), (board.Facts[^1].Caption, board.Facts[^1].Value));
    }

    [Fact]
    public void Stats_and_rows_show_the_gap_to_cost()
    {
        var board = new SupplierReturnDetailBoard(Return(0, 50_000), Vn);

        Assert.Equal(["Giá trị hàng trả", "NCC hoàn tiền", "Trừ công nợ", "Chênh lệch giá vốn"], board.Stats.Select(s => s.Caption));
        Assert.Equal("2 mặt hàng · SL 6", board.Stats[0].Note);
        Assert.Equal(("không hoàn tiền", Tone.Normal), (board.Stats[1].Note, board.Stats[1].Tone));
        Assert.Equal(Tone.Success, board.Stats[2].Tone);
        Assert.Equal("+2.000 ₫", N(board.Stats[3].Value));
        Assert.Equal(("+4.000 ₫", Tone.Normal), (N(board.Rows[0].Difference), board.Rows[0].DifferenceTone));
        Assert.Equal(("−2.000 ₫", Tone.Danger), (N(board.Rows[1].Difference), board.Rows[1].DifferenceTone));
        Assert.Equal(1, board.BelowCostLines);
        Assert.Equal(Tone.Warning, board.Summary.Tone);
    }

    [Fact]
    public void The_slip_as_text_lists_lines_and_settlement()
    {
        var text = N(new SupplierReturnDetailBoard(Return(20_000, 30_000), Vn).ToText());

        Assert.StartsWith("Phiếu trả hàng NCC TN0003 · NPP Minh Phát", text);
        Assert.Contains("Lý do: Hàng cận date", text);
        Assert.Contains("1. SP01 · Sữa hộp: 4 hộp × 10.000 ₫ = 40.000 ₫", text);
        Assert.EndsWith("Giá trị hàng trả 50.000 ₫ · NCC hoàn 20.000 ₫ · Trừ công nợ 30.000 ₫", text);
    }

    [Fact]
    public void A_case_line_shows_the_pack_the_cans_and_the_cost_of_a_case()
    {
        var caseLine = new SupplierReturnLineDto(4, "BIA01", "Bia Tiger", "thùng", 2, 252_000, 504_000, 10_400, 499_200, UnitFactor: 24, BaseUnit: "lon");
        var board = new SupplierReturnDetailBoard(Return(0, 504_000, lines: caseLine), Vn);

        Assert.Equal("1 mặt hàng · SL 48", board.Stats[0].Note);
        var row = Assert.Single(board.Rows);
        Assert.Equal(("thùng (24 lon)", 2m, 249_600m), (row.Unit, row.Quantity, row.CostPrice));
        Assert.Equal("+4.800 ₫", N(row.Difference));
        Assert.Contains("1. BIA01 · Bia Tiger: 2 thùng (= 48 lon) × 252.000 ₫ = 504.000 ₫", N(board.ToText()));
    }
}
