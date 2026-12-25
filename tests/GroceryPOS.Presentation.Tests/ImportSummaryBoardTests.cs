using GroceryPOS.Application.Catalog;
using GroceryPOS.Presentation.Catalog;
using GroceryPOS.Presentation.Mvp;

namespace GroceryPOS.Presentation.Tests;

public sealed class ImportSummaryBoardTests
{
    private static ImportSummary Summary(params ImportRowResult[] rows) => new(
        rows.Count(r => r.Outcome == ImportRowOutcome.Created),
        rows.Count(r => r.Outcome == ImportRowOutcome.Updated),
        rows.Count(r => r.Outcome == ImportRowOutcome.Failed),
        rows);

    private static readonly ImportRowResult Created2 = new(2, "SP001", ImportRowOutcome.Created, null);
    private static readonly ImportRowResult Updated3 = new(3, "SP002", ImportRowOutcome.Updated, null);
    private static readonly ImportRowResult Failed4 = new(4, "SP003", ImportRowOutcome.Failed, "Giá bán phải lớn hơn 0.");
    private static readonly ImportRowResult Failed5 = new(5, "", ImportRowOutcome.Failed, "Thiếu mã sản phẩm.");

    [Fact]
    public void A_clean_import_shows_every_row_in_green()
    {
        var board = new ImportSummaryBoard(Summary(Created2, Updated3));

        Assert.Equal(("Đã nhập xong 2 dòng: tạo mới 1, cập nhật 1.", Tone.Success), board.Headline);
        Assert.False(board.CanFilter);
        Assert.False(board.ShowFailedOnly);
        Assert.False(board.CanCopyFailures);
        Assert.Equal(["Đã tạo", "Đã cập nhật"], board.Rows.Select(r => r.Outcome));
        Assert.Equal("Đang xem tất cả 2 dòng.", board.Showing);
    }

    [Fact]
    public void A_partial_import_opens_on_the_failed_rows()
    {
        var board = new ImportSummaryBoard(Summary(Failed5, Created2, Failed4, Updated3));

        Assert.Equal(Tone.Warning, board.Headline.Tone);
        Assert.StartsWith("Đã nhập 2 dòng, 2 dòng lỗi chưa được nhập.", board.Headline.Text);
        Assert.True(board.CanFilter);
        Assert.True(board.ShowFailedOnly);
        Assert.Equal([4, 5], board.Rows.Select(r => r.RowNumber));
        Assert.All(board.Rows, r => Assert.Equal(Tone.Danger, r.Tone));
        Assert.Equal("Đang xem 2 dòng lỗi trên tổng 4 dòng.", board.Showing);

        board.ShowFailedOnly = false;
        Assert.Equal([4, 5, 2, 3], board.Rows.Select(r => r.RowNumber));
        Assert.Equal("Đang xem tất cả 4 dòng.", board.Showing);
    }

    [Fact]
    public void Failed_rows_are_copied_in_file_order()
    {
        var board = new ImportSummaryBoard(Summary(Failed5, Created2, Failed4));

        Assert.True(board.CanCopyFailures);
        Assert.Equal(
            "Dòng 4 · SP003: Giá bán phải lớn hơn 0." + Environment.NewLine + "Dòng 5 · (chưa có mã): Thiếu mã sản phẩm.",
            board.FailuresText());
    }

    [Fact]
    public void All_failed_or_empty_files_are_called_out()
    {
        var allFailed = new ImportSummaryBoard(Summary(Failed4, Failed5));
        Assert.Equal(Tone.Danger, allFailed.Headline.Tone);
        Assert.Contains("cả 2 dòng đều lỗi", allFailed.Headline.Text);
        Assert.False(allFailed.CanFilter);
        Assert.Equal(2, allFailed.Rows.Count);

        var empty = new ImportSummaryBoard(Summary());
        Assert.Equal(Tone.Warning, empty.Headline.Tone);
        Assert.Empty(empty.Rows);
    }

    [Fact]
    public void Pack_reviews_turn_the_headline_amber_and_come_after_failures()
    {
        var review = PackPriceReview.For("BIA01", "Bia Tiger", "lon", 15_000, 14_000, 12_500, [new("thùng", 24, 340_000)])!;
        var flagged = new ImportRowResult(6, "BIA01", ImportRowOutcome.Updated, review.ShortText, review);
        var board = new ImportSummaryBoard(Summary(Created2, Updated3, flagged));

        Assert.Equal(1, board.PackReviews);
        Assert.Equal(Tone.Warning, board.Headline.Tone);
        Assert.Contains("1 sản phẩm đổi giá lẻ nhưng giá lốc/thùng chưa đổi theo", board.Headline.Text);
        Assert.Equal("BIA01", board.Rows[0].Code);
        Assert.Equal(Tone.Warning, board.Rows[0].Tone);
        Assert.StartsWith("Dòng 6 · BIA01: Giá lẻ 15.000 ₫ → 14.000 ₫: xem lại giá thùng", board.PackReviewsText());
    }

    [Fact]
    public void A_pack_note_without_issues_stays_green()
    {
        var review = PackPriceReview.For("BIA01", "Bia Tiger", "lon", 15_000, 16_000, 12_500, [new("thùng", 24, 340_000)])!;
        var board = new ImportSummaryBoard(Summary(new ImportRowResult(2, "BIA01", ImportRowOutcome.Updated, review.ShortText, review)));

        Assert.Equal(0, board.PackReviews);
        Assert.Equal(Tone.Success, board.Headline.Tone);
        Assert.Equal(Tone.Info, Assert.Single(board.Rows).Tone);
        Assert.Equal(string.Empty, board.PackReviewsText());
    }

    [Fact]
    public void Packs_changed_by_the_sheet_are_counted_and_packs_typed_at_a_loss_shown_in_amber()
    {
        var withUnits = new ImportRowResult(2, "BIA01", ImportRowOutcome.Updated, null) { UnitsChanged = true };
        var atLoss = new ImportRowResult(3, "BIA02", ImportRowOutcome.Created, "Đã lưu đơn vị quy đổi, nhưng xem lại giá: thùng 299.000 ₫ không có lãi.")
        {
            UnitsChanged = true,
            UnitsWarning = "Đã lưu đơn vị quy đổi, nhưng xem lại giá: thùng 299.000 ₫ không có lãi.",
        };

        var clean = new ImportSummaryBoard(Summary(withUnits));
        Assert.Equal(("Đã nhập xong 1 dòng: tạo mới 0, cập nhật 1 (đổi đơn vị quy đổi 1 sản phẩm).", Tone.Success), clean.Headline);

        var board = new ImportSummaryBoard(Summary(withUnits, atLoss));
        Assert.Equal(Tone.Warning, board.Headline.Tone);
        Assert.Contains("1 sản phẩm có giá lốc/thùng vừa nhập bị lỗ hoặc đắt hơn mua lẻ", board.Headline.Text);
        Assert.DoesNotContain("đổi giá lẻ", board.Headline.Text);
        Assert.Equal("BIA02", board.Rows[0].Code);
        Assert.Equal(Tone.Warning, board.Rows[0].Tone);
        Assert.Contains("Dòng 3 · BIA02: Đã lưu đơn vị quy đổi", board.PackReviewsText());
    }
}
