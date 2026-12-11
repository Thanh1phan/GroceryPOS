using GroceryPOS.Application.Common;
using GroceryPOS.Application.Inventory;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Presentation.Inventory;
using GroceryPOS.Presentation.Mvp;

namespace GroceryPOS.Presentation.Tests;

public sealed class StockCountPresenterTests
{
    private sealed class FakeCountView : RecordingView, IStockCountView
    {
        public int Renders { get; private set; }
        public decimal? Typed { get; set; }
        public string? CountedError { get; private set; }
        public int CountedFocused { get; private set; }
        public int ScanFocused { get; private set; }
        public int Beeps { get; private set; }
        public string? Clipboard { get; private set; }
        public bool ClipboardWorks { get; set; } = true;

        public void Render() => Renders++;

        public decimal? CommitCounted() => Typed;

        public void ShowCountedError(string? message) => CountedError = message;

        public void FocusCounted() => CountedFocused++;

        public void FocusScan() => ScanFocused++;

        public void Beep() => Beeps++;

        public bool CopyToClipboard(string text)
        {
            if (ClipboardWorks)
            {
                Clipboard = text;
            }

            return ClipboardWorks;
        }
    }

    private static readonly StockItem Beer = new(1, "BIA01", "8934588012112", "Bia 333", 1, "Đồ uống", "lon", 24, 6, 8_000, 11_000, true);
    private static readonly StockItem Water = new(2, "NUOC01", "8934588063015", "Nước suối", 1, "Đồ uống", "chai", 20, 6, 4_000, 6_000, true);
    private static readonly StockItem Sugar = new(3, "DUONG01", null, "Đường cát", 2, "Gia vị", "kg", 3, 1, 22_000, 26_000, true);
    private static readonly StockItem Old = new(4, "CU01", null, "Hàng cũ", 2, "Gia vị", "cái", 5, 0, 1_000, 2_000, false);

    private static (TestHost Host, StockCountPresenter Presenter, FakeCountView View) Create()
    {
        var host = new TestHost(Permissions.InventoryAdjust);
        host.Inventory.Stock.AddRange([Beer, Water, Sugar, Old]);
        var presenter = host.Get<StockCountPresenter>().For(host.Inventory.Stock.ToList());
        var view = new FakeCountView();
        presenter.Attach(view);
        return (host, presenter, view);
    }

    [Fact]
    public void Opens_empty_with_categories_of_products_in_business_and_a_blocked_status()
    {
        var (host, presenter, _) = Create();
        using var _h = host;

        Assert.Equal(["Đồ uống (2)", "Gia vị (1)"], presenter.Categories.Select(c => c.Name));
        Assert.Equal(["Tất cả (0)", "Chưa đếm (0)", "Lệch (0)", "Khớp (0)"], presenter.FilterNames);
        Assert.StartsWith("Chưa có sản phẩm nào trong phiếu kiểm kê.", presenter.Status.Text);
        Assert.Equal(Tone.Muted, presenter.Status.Tone);
        Assert.False(presenter.CanComplete);
        Assert.False(presenter.CanEditSelected);
        Assert.Equal("Quét mã hoặc thêm sản phẩm để bắt đầu kiểm kê.", presenter.EmptyText);
    }

    [Fact]
    public void Scan_counts_selects_the_line_and_a_miss_beeps_in_red()
    {
        var (host, presenter, view) = Create();
        using var _h = host;

        presenter.Scan("12*8934588012112");
        Assert.Equal(12m, presenter.Selected!.Counted);
        Assert.Equal(Tone.Success, presenter.Status.Tone);
        Assert.Equal(("Thiếu 12 lon (−96.000 ₫)", Tone.Danger), presenter.SelectedPreview);
        Assert.Equal("Số lượng thực tế (lon)", presenter.CountedCaption);

        presenter.Scan("000");
        Assert.Equal(1, view.Beeps);
        Assert.Equal(Tone.Danger, presenter.Status.Tone);
        Assert.Contains("\"000\"", presenter.Status.Text);
        Assert.Equal(2, view.ScanFocused);
    }

    [Fact]
    public void Enter_writes_the_count_and_walks_to_the_next_uncounted_product()
    {
        var (host, presenter, view) = Create();
        using var _h = host;
        presenter.AddAll();
        Assert.Equal(1, presenter.Selected!.ProductId); // first uncounted is selected

        view.Typed = 24;
        presenter.ApplyCounted(moveNext: true);
        Assert.Equal(2, presenter.Selected!.ProductId);
        Assert.Equal(1, view.CountedFocused);

        presenter.Select(presenter.Sheet.Find(3));
        view.Typed = 2;
        presenter.ApplyCounted(moveNext: true);
        Assert.Equal(2, presenter.Selected!.ProductId); // wraps back to the one skipped

        view.Typed = 21;
        presenter.ApplyCounted(moveNext: true);
        Assert.Contains("Đã đếm hết", presenter.Status.Text);
        Assert.Equal(["Tất cả (3)", "Chưa đếm (0)", "Lệch (2)", "Khớp (1)"], presenter.FilterNames);
        Assert.Equal("3 / 3", presenter.Progress.Value);
        Assert.Equal("−22.000 ₫", presenter.Shortage.Value);
        Assert.Equal("+4.000 ₫", presenter.Surplus.Value);
        Assert.Equal("−18.000 ₫", presenter.Net.Value);
        Assert.Equal(Tone.Danger, presenter.Net.Tone);
    }

    [Fact]
    public void Negative_count_is_shown_on_the_field_and_nothing_moves()
    {
        var (host, presenter, view) = Create();
        using var _h = host;
        presenter.AddAll();

        view.Typed = -1;
        presenter.ApplyCounted(moveNext: true);

        Assert.NotNull(view.CountedError);
        Assert.Equal(1, presenter.Selected!.ProductId);
        Assert.False(presenter.Selected.IsCounted);
    }

    [Fact]
    public void Filter_keeps_the_selection_visible_and_counting_the_last_visible_line_moves_on()
    {
        var (host, presenter, view) = Create();
        using var _h = host;
        presenter.AddAll();
        view.Typed = 24;
        presenter.ApplyCounted(moveNext: false); // BIA01 khớp

        presenter.SetFilter(StockCountFilter.Uncounted);
        Assert.Equal([2, 3], presenter.VisibleLines.Select(l => l.ProductId));
        Assert.Equal(2, presenter.Selected!.ProductId);

        presenter.SetFilter(StockCountFilter.Mismatch);
        Assert.Empty(presenter.VisibleLines);
        Assert.Null(presenter.Selected);
        Assert.Equal("Chưa có sản phẩm nào lệch sổ sách.", presenter.EmptyText);

        presenter.SetFilter(StockCountFilter.Matched);
        Assert.Equal(1, presenter.Selected!.ProductId);
        view.Typed = 20;
        presenter.ApplyCounted(moveNext: true); // next uncounted is hidden by "Khớp": switches to "Chưa đếm"
        Assert.Equal(StockCountFilter.Uncounted, presenter.Filter);
        Assert.Equal(2, presenter.Selected!.ProductId);
    }

    [Fact]
    public void Revision_changes_with_lines_and_filter_but_not_with_selection()
    {
        var (host, presenter, _) = Create();
        using var _h = host;
        presenter.AddAll();
        var revision = presenter.Revision;

        presenter.Select(presenter.Sheet.Find(2));
        Assert.Equal(revision, presenter.Revision);

        presenter.SetFilter(StockCountFilter.Uncounted);
        Assert.NotEqual(revision, presenter.Revision);
    }

    [Fact]
    public void Remove_selects_the_line_that_took_its_place_and_match_rest_asks_first()
    {
        var (host, presenter, view) = Create();
        using var _h = host;
        presenter.AddAll();
        presenter.Select(presenter.Sheet.Find(2));

        presenter.RemoveSelected();
        Assert.Equal(3, presenter.Selected!.ProductId);
        Assert.Equal(2, presenter.Sheet.Lines.Count);

        view.ConfirmAnswer = false;
        presenter.MatchRest();
        Assert.Equal(2, presenter.Sheet.UncountedCount);

        view.ConfirmAnswer = true;
        presenter.MatchRest();
        Assert.Equal(0, presenter.Sheet.UncountedCount);
        Assert.Equal(2, view.Questions.Count);
        Assert.Equal(Tone.Success, presenter.Progress.Tone);
    }

    [Fact]
    public void Copy_lists_the_mismatches_and_only_toasts_when_the_clipboard_worked()
    {
        var (host, presenter, view) = Create();
        using var _h = host;
        presenter.Scan("22*BIA01");
        presenter.SetNote("Quầy đồ uống");

        presenter.CopyMismatches();
        Assert.Equal(
            "Chênh lệch kiểm kê (1 SP):\r\nBIA01 – Bia 333 (lon): sổ sách 24, thực tế 22, thiếu 2 → −16.000 ₫\r\n"
                .Replace("\r\n", Environment.NewLine, StringComparison.Ordinal)
            + "Thiếu −16.000 ₫ · thừa 0 ₫ · chênh lệch ròng −16.000 ₫" + Environment.NewLine + "Ghi chú: Quầy đồ uống",
            view.Clipboard);
        Assert.Single(view.Successes);

        view.ClipboardWorks = false;
        presenter.CopyMismatches();
        Assert.Single(view.Successes);
    }

    [Fact]
    public async Task Complete_rereads_stock_names_sales_made_while_counting_and_saves_counted_lines_only()
    {
        var (host, presenter, view) = Create();
        using var _h = host;
        presenter.AddAll();
        presenter.Scan("22*BIA01");
        host.Inventory.Stock[0] = Beer with { StockQuantity = 23 }; // one sold while counting

        var saved = await presenter.CompleteAsync();

        Assert.True(saved);
        var question = Assert.Single(view.Questions);
        Assert.Contains("1 sản phẩm đã thay đổi tồn từ lúc mở phiếu", question);
        Assert.Contains("Bia 333: sổ sách 24 → 23 lon", question);
        Assert.Contains("2 sản phẩm chưa đếm sẽ giữ nguyên tồn kho.", question);
        Assert.Equal([new StockCountLine(1, 22)], host.Inventory.LastCount!.Lines);
        Assert.Equal(-1m, presenter.Sheet.Find(1)!.Variance);
        Assert.StartsWith("Đã lưu phiếu kiểm kê KK261211-0001.", Assert.Single(view.Infos));
        Assert.NotNull(presenter.Saved);
        Assert.True(presenter.CanClose());
        Assert.False(await presenter.CompleteAsync()); // a second F9 does nothing
    }

    [Fact]
    public async Task Complete_stops_on_blocker_refusal_read_failure_and_save_failure()
    {
        var (host, presenter, view) = Create();
        using var _h = host;

        Assert.False(await presenter.CompleteAsync());
        Assert.Equal(Tone.Danger, presenter.Status.Tone);
        Assert.DoesNotContain("stock", host.Inventory.Calls);

        presenter.Scan("BIA01");
        view.ConfirmAnswer = false;
        Assert.False(await presenter.CompleteAsync());
        Assert.DoesNotContain(host.Inventory.Calls, c => c.StartsWith("count", StringComparison.Ordinal));

        view.ConfirmAnswer = true;
        host.Inventory.FailStockWith = new Error("db", "Mất kết nối");
        Assert.False(await presenter.CompleteAsync());
        Assert.Contains("Không đọc được tồn kho hiện tại: Mất kết nối", presenter.Status.Text);

        host.Inventory.FailStockWith = null;
        host.Inventory.FailCountWith = Error.Validation("Sản phẩm đã bị xóa.");
        Assert.False(await presenter.CompleteAsync());
        Assert.Equal(("Sản phẩm đã bị xóa.", Tone.Danger), presenter.Status);
        Assert.False(presenter.IsBusy);
        Assert.True(presenter.CanComplete);
    }

    [Fact]
    public void Closing_with_counted_lines_asks_in_red()
    {
        var (host, presenter, view) = Create();
        using var _h = host;
        Assert.True(presenter.CanClose());

        presenter.Scan("BIA01");
        view.ConfirmAnswer = false;
        Assert.False(presenter.CanClose());
        Assert.Single(view.DangerQuestions);
    }
}
