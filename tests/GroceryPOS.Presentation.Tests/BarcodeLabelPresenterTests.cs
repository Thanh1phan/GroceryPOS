using GroceryPOS.Application.Catalog.Labels;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Sales;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Presentation.Catalog;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Sales;

namespace GroceryPOS.Presentation.Tests;

public sealed class BarcodeLabelPresenterTests
{
    private sealed class FakeLabelView : RecordingView, IBarcodeLabelView
    {
        public IReadOnlyList<LabelLine> Lines { get; private set; } = Array.Empty<LabelLine>();
        public int? Selected { get; private set; }
        public (string Text, Tone Tone) Summary { get; private set; }
        public List<string> Searches { get; } = new();
        public ProductSearchPick? Pick { get; set; }
        public List<LabelSheetPlan> Previews { get; } = new();

        public void ShowLines(IReadOnlyList<LabelLine> lines, int? select)
        {
            Lines = lines.ToList();
            Selected = select;
        }

        public void ShowSummary(string text, Tone tone) => Summary = (text, tone);

        public ProductSearchPick? SearchProduct(string term)
        {
            Searches.Add(term);
            return Pick;
        }

        public void ShowPrintPreview(LabelSheetPlan plan) => Previews.Add(plan);
    }

    private static readonly LabelProduct Milk = new(1, "SUA01", "Sữa tươi 180ml", "hộp", 8_000, "8934673123457", 48, true);
    private static readonly LabelProduct Rice = new(2, "GAO01", "Gạo ST25", "kg", 32_000, null, 12.5m, true);
    private static readonly LabelProduct Cake = new(3, "BANH01", "Bánh bò", "cái", 5_000, null, 0, true);
    private static readonly LabelProduct Stopped = new(4, "KEO01", "Kẹo cũ", "gói", 2_000, null, 3, false);
    private static readonly LabelProduct Internal = new(5, "NB01", "Trứng gà", "quả", 3_500, "NOIBO-5", 60, true);

    private static (TestHost Host, BarcodeLabelPresenter Presenter, FakeLabelView View) Create(bool canManage = true, params int[] initial)
    {
        var host = canManage ? new TestHost(Permissions.ProductsView, Permissions.ProductsManage) : new TestHost(Permissions.ProductsView);
        host.Labels.Add(Milk, Rice, Cake, Stopped, Internal);
        var presenter = host.Get<BarcodeLabelPresenter>().For(initial);
        var view = new FakeLabelView();
        presenter.Attach(view);
        return (host, presenter, view);
    }

    private static ProductSearchPick PickOf(LabelProduct product, decimal quantity = 1, int factor = 1) =>
        new(new PosProductDto(product.Id, product.Code, product.Barcode, product.Name, product.Unit, product.SellPrice, 0, product.StockQuantity, false, factor), quantity);

    [Fact]
    public async Task Loads_the_products_picked_on_San_pham_and_skips_stopped_ones()
    {
        var (_, presenter, view) = Create(true, 1, 4, 2, 99);

        await presenter.LoadAsync();

        Assert.Equal([1, 2], view.Lines.Select(l => l.Product.Id));
        Assert.All(view.Lines, l => Assert.Equal(1, l.Copies));
        Assert.Single(view.Infos, "Bỏ qua 1 sản phẩm đã ngừng bán.");
        Assert.Equal(0, view.Selected);
        Assert.StartsWith("2 sản phẩm · 2 tem · 1 tờ A4 · 1 sản phẩm chưa có mã vạch", view.Summary.Text);
        Assert.Equal(Tone.Warning, view.Summary.Tone);
    }

    [Fact]
    public async Task Nothing_picked_shows_the_empty_hint_and_a_failed_read_warns()
    {
        var (host, presenter, view) = Create();
        await presenter.LoadAsync();
        Assert.Equal((BarcodeLabelPresenter.EmptyList, Tone.Muted), view.Summary);

        var (failing, p2, v2) = Create(true, 1);
        failing.Labels.FailWith = Error.Forbidden();
        await p2.LoadAsync();
        Assert.Single(v2.Warnings);
        Assert.Empty(v2.Lines);
        Assert.Empty(host.Labels.Calls);
    }

    [Fact]
    public async Task A_scan_adds_at_once_and_counts_copies_with_the_star_prefix()
    {
        var (_, presenter, view) = Create();

        await presenter.AddAsync("8934673123457");
        await presenter.AddAsync("3*8934673123457");
        await presenter.AddAsync("2.5*gao01");
        await presenter.AddAsync("   ");

        Assert.Equal([(1, 4), (2, 3)], view.Lines.Select(l => (l.Product.Id, l.Copies)));
        Assert.Equal(1, view.Selected);
        Assert.Empty(view.Searches);

        await presenter.AddAsync("9999*SUA01");
        Assert.Equal(LabelSheetPlanner.MaxCopiesPerProduct, view.Lines[0].Copies);
    }

    [Fact]
    public async Task A_name_opens_the_search_and_the_pick_is_read_again()
    {
        var (host, presenter, view) = Create();
        view.Pick = PickOf(Milk, quantity: 2);
        host.Labels.Products[1] = Milk with { SellPrice = 8_500 }; // repriced after the search list was shown

        await presenter.AddAsync("2*sua tuoi");

        Assert.Equal(["sua tuoi"], view.Searches);
        Assert.Equal((1, 2, 8_500m), (view.Lines[0].Product.Id, view.Lines[0].Copies, view.Lines[0].Product.SellPrice));

        view.Pick = null;
        await presenter.AddAsync("khong co");
        Assert.Single(view.Lines);
    }

    [Fact]
    public async Task A_pack_picked_in_the_search_prints_the_single_unit_and_says_so()
    {
        var (_, presenter, view) = Create();
        view.Pick = PickOf(Milk, factor: 48);

        await presenter.AddAsync("thùng sữa");

        Assert.Single(view.Lines);
        Assert.Contains("đơn vị lẻ (hộp)", Assert.Single(view.Infos));
    }

    [Fact]
    public async Task Stopped_products_and_lookup_errors_are_not_added()
    {
        var (host, presenter, view) = Create();

        await presenter.AddAsync("KEO01");
        Assert.Contains("đã ngừng bán", Assert.Single(view.Warnings));

        host.Labels.FailWith = Error.Forbidden("Không có quyền");
        await presenter.AddAsync("SUA01");
        Assert.Equal(["Không có quyền"], view.Errors);
        Assert.Empty(view.Lines);
        Assert.Empty(view.Searches);
    }

    [Fact]
    public async Task Hang_chua_co_ma_adds_only_active_products_without_a_barcode_once()
    {
        var (host, presenter, view) = Create(true, 2);
        await presenter.LoadAsync();

        await presenter.AddWithoutBarcodeAsync();
        Assert.Equal([2, 3], view.Lines.Select(l => l.Product.Id));
        Assert.Single(view.Successes, "Đã thêm 1 sản phẩm chưa có mã vạch.");

        await presenter.AddWithoutBarcodeAsync();
        Assert.Single(view.Infos, "Các sản phẩm chưa có mã đã có trong danh sách.");

        host.Labels.Products.Remove(2);
        host.Labels.Products.Remove(3);
        await presenter.AddWithoutBarcodeAsync();
        Assert.Contains("Mọi sản phẩm đang bán đều đã có mã vạch.", view.Infos);
    }

    [Fact]
    public async Task Copies_remove_clear_and_copies_from_stock()
    {
        var (_, presenter, view) = Create(true, 1, 2, 3);
        await presenter.LoadAsync();

        presenter.SetCopies(0, 0);
        Assert.Equal(1, view.Lines[0].Copies);
        presenter.SetCopies(0, 7.2m);
        Assert.Equal(8, view.Lines[0].Copies);
        presenter.SetCopies(9, 5); // no such row
        presenter.SetCopies(1, 100_000);
        Assert.Equal(500, view.Lines[1].Copies);

        presenter.CopiesFromStock();
        Assert.Equal([48, 13, 1], view.Lines.Select(l => l.Copies)); // 12.5 kg → 13 labels, no stock → 1

        presenter.Remove(2);
        Assert.Equal((2, 1), (view.Lines.Count, view.Selected));
        presenter.Remove(-1);
        presenter.Clear();
        Assert.Empty(view.Lines);
        Assert.Equal(0, presenter.TotalLabels);
    }

    [Fact]
    public void Paper_and_start_slot_are_kept_within_the_sheet()
    {
        var (_, presenter, _) = Create();

        presenter.SetStartSlot(44);
        Assert.Equal(44, presenter.StartSlot);
        presenter.SetStartSlot(100);
        Assert.Equal(44, presenter.StartSlot);
        presenter.SetStartSlot(-3);
        Assert.Equal(0, presenter.StartSlot);

        presenter.SetStartSlot(10);
        presenter.SetPaper(LabelPaper.Roll40x30);
        Assert.Equal((LabelLayout.Roll, 0), (presenter.Layout, presenter.StartSlot));
        presenter.SetStartSlot(5);
        Assert.Equal(0, presenter.StartSlot);
        presenter.SetPaper(LabelPaper.A4Sheet);
        Assert.Equal(LabelLayout.A4, presenter.Layout);
    }

    [Fact]
    public async Task Summary_counts_pages_for_the_paper()
    {
        var (_, presenter, view) = Create(true, 1);
        await presenter.LoadAsync();
        presenter.SetCopies(0, 46);
        Assert.Equal(("1 sản phẩm · 46 tem · 2 tờ A4", Tone.Normal), view.Summary);

        presenter.SetStartSlot(44);
        Assert.Equal("1 sản phẩm · 46 tem · 2 tờ A4", view.Summary.Text);
        presenter.SetStartSlot(45 - 1);
        presenter.SetCopies(0, 2);
        Assert.Equal("1 sản phẩm · 2 tem · 2 tờ A4", view.Summary.Text);

        presenter.SetPaper(LabelPaper.Roll40x30);
        Assert.Equal("1 sản phẩm · 2 tem · 2 tem cuộn", view.Summary.Text);
    }

    [Fact]
    public async Task Too_many_labels_are_flagged_and_not_previewed()
    {
        var (host, presenter, view) = Create();
        for (var id = 10; id < 21; id++)
        {
            host.Labels.Add(Milk with { Id = id, Code = $"S{id}", Barcode = null });
            await presenter.AddAsync($"500*S{id}");
        }

        Assert.Equal(Tone.Danger, view.Summary.Tone);
        view.ConfirmAnswer = false;
        await presenter.PreviewAsync();
        Assert.Empty(view.Previews);
        Assert.Contains("tối đa 5.000 tem", view.Warnings.Last());
    }

    [Fact]
    public async Task Preview_of_an_empty_list_warns()
    {
        var (_, presenter, view) = Create();

        await presenter.PreviewAsync();

        Assert.Equal([BarcodeLabelPresenter.EmptyList], view.Warnings);
        Assert.Empty(view.Previews);
    }

    [Fact]
    public async Task Preview_rereads_prices_and_drops_products_stopped_meanwhile()
    {
        var (host, presenter, view) = Create(true, 1, 5);
        await presenter.LoadAsync();
        presenter.SetCopies(0, 2);
        host.Labels.Products[1] = Milk with { SellPrice = 9_000 };
        host.Labels.Products[5] = Internal with { IsActive = false };

        await presenter.PreviewAsync();

        var plan = Assert.Single(view.Previews);
        Assert.Equal(2, plan.Labels.Count);
        Assert.All(plan.Labels, l => Assert.Equal((9_000m, "9.000 ₫"), (l.Item.Price, l.Item.PriceText)));
        Assert.Contains("Trứng gà", Assert.Single(view.Warnings));
        Assert.Contains("Giá bán của 1 sản phẩm vừa thay đổi", Assert.Single(view.Infos));
        Assert.Empty(view.Questions); // everything left has a barcode
    }

    [Fact]
    public async Task Preview_offers_in_store_codes_and_prints_them()
    {
        var (host, presenter, view) = Create(true, 2, 3, 1);
        await presenter.LoadAsync();

        await presenter.PreviewAsync();

        Assert.Contains("2 sản phẩm chưa có mã vạch", Assert.Single(view.Questions));
        Assert.Contains("assign:2,3", host.Labels.Calls);
        var plan = Assert.Single(view.Previews);
        Assert.Equal([InStoreBarcode.Create(1), InStoreBarcode.Create(2), "8934673123457"], plan.Labels.Select(l => l.Item.Barcode));
        Assert.All(plan.Labels, l => Assert.NotNull(l.Item.Symbol));
        Assert.Single(view.Successes, "Đã tạo mã vạch cho 2 sản phẩm.");
        Assert.Equal(Tone.Normal, view.Summary.Tone);
    }

    [Fact]
    public async Task Declining_the_codes_still_previews_price_labels()
    {
        var (host, presenter, view) = Create(true, 2);
        await presenter.LoadAsync();
        view.ConfirmAnswer = false;

        await presenter.PreviewAsync();

        Assert.DoesNotContain(host.Labels.Calls, c => c.StartsWith("assign", StringComparison.Ordinal));
        var label = Assert.Single(Assert.Single(view.Previews).Labels).Item;
        Assert.Null(label.Barcode);
        Assert.Equal("GAO01", label.CodeText);
    }

    [Fact]
    public async Task Without_products_manage_no_codes_are_offered_and_labels_print_as_price_labels()
    {
        var (host, presenter, view) = Create(false, 2, 5);
        await presenter.LoadAsync();
        Assert.Contains("(in tem giá)", view.Summary.Text);

        await presenter.PreviewAsync();
        Assert.Empty(view.Questions);
        Assert.Single(view.Previews);

        await presenter.AssignBarcodesAsync();
        Assert.Equal([BarcodeLabelService.AssignNotAllowed], view.Warnings);
        Assert.DoesNotContain(host.Labels.Calls, c => c.StartsWith("assign", StringComparison.Ordinal));
        Assert.Equal(["Mã không phải EAN – in mã dạng chữ", "Chưa có mã – tạo mã nội bộ hoặc in tem giá"], view.Lines.Select(l => l.Note).Reverse());
    }

    [Fact]
    public async Task Tao_ma_noi_bo_asks_then_assigns_and_reports_codes_taken_meanwhile()
    {
        var (host, presenter, view) = Create(true, 2, 3);
        await presenter.LoadAsync();

        view.ConfirmAnswer = false;
        await presenter.AssignBarcodesAsync();
        Assert.DoesNotContain(host.Labels.Calls, c => c.StartsWith("assign", StringComparison.Ordinal));

        view.ConfirmAnswer = true;
        host.Labels.Products[3] = Cake with { Barcode = "8930000000013" }; // scanned in on another machine
        await presenter.AssignBarcodesAsync();
        Assert.Equal("Đã tạo mã vạch cho 1 sản phẩm. 1 sản phẩm đã có mã từ trước.", Assert.Single(view.Successes));
        Assert.All(view.Lines, l => Assert.True(l.HasBarcode));

        await presenter.AssignBarcodesAsync();
        Assert.Contains("đều đã có mã vạch", view.Infos.Last());
    }

    [Fact]
    public async Task A_failed_assignment_keeps_the_dialog_and_shows_why()
    {
        var (host, presenter, view) = Create(true, 2);
        await presenter.LoadAsync();
        host.Labels.AssignFailWith = new Error("barcode.in_store_exhausted", "Đã hết dải mã vạch nội bộ");

        await presenter.PreviewAsync();

        Assert.Contains("assign:2", host.Labels.Calls);
        Assert.Empty(view.Previews);
        Assert.Equal(["Đã hết dải mã vạch nội bộ"], view.Warnings);
        Assert.Empty(view.Successes);
        Assert.False(view.Lines.Single().HasBarcode);
    }

    [Fact]
    public void Line_texts()
    {
        Assert.Equal(("8.000 ₫", "8934673123457", string.Empty, Tone.Normal), (new LabelLine(Milk, 1).PriceText, new LabelLine(Milk, 1).BarcodeText, new LabelLine(Milk, 1).Note, new LabelLine(Milk, 1).NoteTone));
        Assert.Equal(("Chưa có mã vạch", Tone.Warning), (new LabelLine(Rice, 1).BarcodeText, new LabelLine(Rice, 1).NoteTone));
        Assert.Equal(Tone.Muted, new LabelLine(Internal, 1).NoteTone);
        Assert.Equal(1, BarcodeLabelPresenter.ClampCopies(-4));
        Assert.Equal(2, BarcodeLabelPresenter.ClampCopies(1.01m));
    }
}
