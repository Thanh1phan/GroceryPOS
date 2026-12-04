using GroceryPOS.Application.Sales;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Sales;

namespace GroceryPOS.Presentation.Tests;

/// <summary>Tìm sản phẩm (F3) dialog of the POS screen.</summary>
public sealed class ProductSearchPresenterTests
{
    private static readonly PosProductDto Mi1 = new(11, "MI01", "8934563138165", "Mì Hảo Hảo tôm chua cay", "gói", 4_500, 8, 120, false);
    private static readonly PosProductDto Mi2 = new(12, "MI02", null, "Mì Omachi sườn", "gói", 8_000, 8, 3, true);
    private static readonly PosProductDto Mi3 = new(13, "MI03", null, "Mì ly Modern", "ly", 9_000, 8, 0, true);
    private static readonly PosProductDto Milk = new(1, "SUA01", null, "Sữa tươi 1L", "hộp", 32_000, 8, 50, false);

    private sealed class FakeSearchView : RecordingView, IProductSearchView
    {
        public IReadOnlyList<ProductSearchRow> Rows { get; private set; } = Array.Empty<ProductSearchRow>();
        public ProductSearchRow? SelectedRow { get; private set; }
        public (string Text, Tone Tone) Status { get; private set; }
        public bool Busy { get; private set; }
        public int ResultFocuses { get; private set; }

        public void ShowResults(IReadOnlyList<ProductSearchRow> rows, ProductSearchRow? select)
        {
            Rows = rows;
            SelectedRow = select ?? rows.FirstOrDefault();
        }

        public void ShowStatus(string text, Tone tone) => Status = (text, tone);

        public void SetBusy(bool busy) => Busy = busy;

        public void FocusResults() => ResultFocuses++;
    }

    private static (TestHost Host, ProductSearchPresenter Presenter, FakeSearchView View) Create(string term = "")
    {
        var host = new TestHost();
        host.PosLookup.Catalog.AddRange([Mi1, Mi2, Mi3, Milk]);
        foreach (var p in new[] { Mi1, Mi2, Mi3, Milk })
        {
            host.PosLookup.ByCode[p.Code] = p;
        }

        var presenter = host.Get<ProductSearchPresenter>().For(term);
        var view = new FakeSearchView();
        presenter.Attach(view);
        return (host, presenter, view);
    }

    [Fact]
    public async Task Search_lists_matches_with_stock_colours_and_a_count()
    {
        var (host, presenter, view) = Create(" mì ");
        using var _ = host;
        Assert.Equal("mì", presenter.InitialTerm);

        await presenter.SearchAsync(presenter.InitialTerm);

        Assert.Equal(["MI01", "MI02", "MI03"], view.Rows.Select(r => r.Code));
        Assert.Equal(("120", Tone.Normal), (view.Rows[0].StockText, view.Rows[0].StockTone));
        Assert.Equal(("3 · sắp hết", Tone.Warning), (view.Rows[1].StockText, view.Rows[1].StockTone));
        Assert.Equal(("Hết (0)", Tone.Danger), (view.Rows[2].StockText, view.Rows[2].StockTone));
        Assert.Equal(("Tìm thấy 3 sản phẩm.", Tone.Muted), view.Status);
        Assert.False(view.Busy);
    }

    [Fact]
    public async Task Quantity_prefix_is_kept_and_flags_rows_without_enough_stock()
    {
        var (host, presenter, view) = Create("5*mì");
        using var _ = host;

        await presenter.SearchAsync(presenter.InitialTerm);

        Assert.Equal("search:mì", host.PosLookup.Calls.Single());
        Assert.Equal(5, presenter.Quantity);
        Assert.Equal("Tìm thấy 3 sản phẩm · số lượng 5.", view.Status.Text);
        Assert.Equal(("3 · không đủ", Tone.Warning), (view.Rows[1].StockText, view.Rows[1].StockTone));

        Assert.True(await presenter.PickAsync("5*mì", view.Rows[0]));
        Assert.Equal(new ProductSearchPick(Mi1, 5), presenter.Selected);
    }

    [Fact]
    public async Task Empty_term_shows_the_hint_and_no_match_says_so()
    {
        var (host, presenter, view) = Create();
        using var _ = host;

        await presenter.SearchAsync("  ");
        Assert.Equal((ProductSearchPresenter.HintText, Tone.Muted), view.Status);
        Assert.Empty(host.PosLookup.Calls);

        await presenter.SearchAsync("bia");
        Assert.Empty(view.Rows);
        Assert.Equal(("Không tìm thấy sản phẩm đang bán phù hợp với \"bia\".", Tone.Warning), view.Status);
        Assert.False(await presenter.PickAsync("bia", null));
    }

    [Fact]
    public async Task A_full_page_asks_to_type_more()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        host.PosLookup.Catalog.AddRange(Enumerable.Range(100, 60)
            .Select(i => new PosProductDto(i, $"KEO{i}", null, $"Kẹo số {i}", "gói", 1_000, 0, 10, false)));

        await presenter.SearchAsync("kẹo");

        Assert.Equal(ProductSearchPresenter.Take, view.Rows.Count);
        Assert.Equal(("Hiển thị 50 sản phẩm đầu tiên – gõ thêm để thu hẹp.", Tone.Warning), view.Status);
    }

    [Fact]
    public async Task Newest_search_wins_over_a_slow_earlier_one()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        var slow = new TaskCompletionSource();
        host.PosLookup.BeforeSearchReturns["mì"] = () => slow.Task;

        var first = presenter.SearchAsync("mì");
        Assert.True(view.Busy);
        await presenter.SearchAsync("sữa");
        Assert.True(view.Busy); // the "mì" search is still running
        slow.SetResult();
        await first;

        Assert.Equal("SUA01", Assert.Single(view.Rows).Code);
        Assert.False(view.Busy);
    }

    [Fact]
    public async Task A_failed_search_clears_the_old_rows_and_shows_the_error_in_red()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        await presenter.SearchAsync("mì");
        host.PosLookup.SearchThrows = new InvalidOperationException("database is locked");

        await presenter.SearchAsync("sữa");

        Assert.Empty(view.Rows);
        Assert.Equal(("Không tìm được sản phẩm (database is locked). Nhấn Enter để thử lại.", Tone.Danger), view.Status);

        // Enter retries the same term instead of picking nothing.
        host.PosLookup.SearchThrows = null;
        Assert.True(await presenter.PickAsync("sữa", null));
        Assert.Equal(Milk, presenter.Selected!.Product);
    }

    [Fact]
    public async Task Enter_on_a_term_typed_faster_than_the_debounce_searches_it_first()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        await presenter.SearchAsync("sữa");

        // The cashier typed "mì" and pressed Enter before the list was searched: the milk row is still selected.
        Assert.False(await presenter.PickAsync("mì", view.SelectedRow));

        Assert.Null(presenter.Selected);
        Assert.Equal(3, view.Rows.Count);
        Assert.Equal(1, view.ResultFocuses);

        // A term with one match is picked straight away.
        Assert.True(await presenter.PickAsync("omachi", view.SelectedRow));
        Assert.Equal(Mi2, presenter.Selected!.Product);
    }

    [Fact]
    public async Task Pick_re_reads_the_product_and_asks_again_when_the_price_changed()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        await presenter.SearchAsync("mì");
        host.PosLookup.ByCode["MI01"] = Mi1 with { SellPrice = 5_000 };

        Assert.False(await presenter.PickAsync("mì", view.Rows[0]));

        Assert.Null(presenter.Selected);
        Assert.Equal(("Giá \"Mì Hảo Hảo tôm chua cay\" vừa đổi từ 4.500 ₫ thành 5.000 ₫. Báo lại giá cho khách rồi nhấn Enter lần nữa.", Tone.Warning), view.Status);
        Assert.Equal(5_000, view.Rows[0].SellPrice);
        Assert.Equal("MI01", view.SelectedRow!.Code);

        Assert.True(await presenter.PickAsync("mì", view.SelectedRow));
        Assert.Equal(5_000, presenter.Selected!.Product.SellPrice);
    }

    [Fact]
    public async Task Pick_takes_the_fresh_stock_without_asking_again()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        await presenter.SearchAsync("mì");
        host.PosLookup.ByCode["MI01"] = Mi1 with { StockQuantity = 80 };

        Assert.True(await presenter.PickAsync("mì", view.Rows[0]));
        Assert.Equal(80, presenter.Selected!.Product.StockQuantity);
    }

    [Fact]
    public async Task A_product_stopped_meanwhile_is_named_and_removed_from_the_list()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        await presenter.SearchAsync("mì");
        host.PosLookup.ByCode.Remove("MI02");

        Assert.False(await presenter.PickAsync("mì", view.Rows[1]));

        Assert.Null(presenter.Selected);
        Assert.Equal(["MI01", "MI03"], view.Rows.Select(r => r.Code));
        Assert.Equal(Tone.Danger, view.Status.Tone);
        Assert.StartsWith("\"Mì Omachi sườn\" không còn bán được:", view.Status.Text);
    }

    [Fact]
    public async Task Pick_without_a_selection_points_to_the_list()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        await presenter.SearchAsync("mì");

        Assert.False(await presenter.PickAsync("mì", null));

        Assert.Equal(("Chọn một sản phẩm trong danh sách rồi nhấn Enter.", Tone.Warning), view.Status);
        Assert.Equal(1, view.ResultFocuses);
    }

    [Fact]
    public async Task A_search_finishing_after_the_dialog_closed_is_ignored()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        var slow = new TaskCompletionSource();
        host.PosLookup.BeforeSearchReturns["mì"] = () => slow.Task;

        var pending = presenter.SearchAsync("mì");
        view.IsAlive = false;
        slow.SetResult();
        await pending;

        Assert.Empty(view.Rows);
    }
}
