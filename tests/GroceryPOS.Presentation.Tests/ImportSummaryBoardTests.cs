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
}
