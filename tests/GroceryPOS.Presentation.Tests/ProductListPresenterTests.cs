using GroceryPOS.Application.Catalog;
using GroceryPOS.Application.Common;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Presentation.Catalog;

namespace GroceryPOS.Presentation.Tests;

public sealed class ProductListPresenterTests
{
    private sealed class FakeListView : RecordingView, IProductListView
    {
        public bool EditorResult { get; set; }
        public string? FileToImport { get; set; }
        public List<ProductDetail?> OpenedFor { get; } = new();
        public List<ProductListItem> HistoryFor { get; } = new();
        public List<(string Name, byte[] Content)> Saved { get; } = new();
        public List<ImportSummary> Summaries { get; } = new();
        public List<string> FileProblems { get; } = new();
        public List<string> BusyMessages { get; } = new();
        public int Reloads { get; private set; }

        public bool OpenEditor(ProductDetail? product)
        {
            OpenedFor.Add(product);
            return EditorResult;
        }

        public void OpenPriceHistory(ProductListItem product) => HistoryFor.Add(product);

        public List<ProductUnitsDto> UnitsFor { get; } = new();

        public bool OpenUnits(ProductUnitsDto product)
        {
            UnitsFor.Add(product);
            return EditorResult;
        }

        public string? PickImportFile() => FileToImport;

        public Task SaveExcelAsync(string suggestedFileName, byte[] content)
        {
            Saved.Add((suggestedFileName, content));
            return Task.CompletedTask;
        }

        public void ShowImportSummary(ImportSummary summary) => Summaries.Add(summary);

        public void ShowFileProblem(string message, string title, string details) => FileProblems.Add(message);

        public Task<T> RunBusyAsync<T>(Func<Task<T>> work, string message)
        {
            BusyMessages.Add(message);
            return work();
        }

        public Task ReloadAsync()
        {
            Reloads++;
            return Task.CompletedTask;
        }

        public List<IReadOnlyList<int>> LabelsFor { get; } = new();

        public void OpenLabels(IReadOnlyList<int> productIds) => LabelsFor.Add(productIds);
    }

    internal static readonly ProductListItem Milk = new(7, "SUA01", "8934673123457", "Sữa tươi Vinamilk 180ml", 1, "Sữa", "hộp", 6_500, 8_000, 8, 48, 12, true);

    internal static readonly ProductDetail MilkDetail = new(7, "SUA01", "8934673123457", "Sữa tươi Vinamilk 180ml", 1, "Sữa", "hộp", 6_500, 8_000, 8, 48, 12, true);

    private static (TestHost Host, ProductListPresenter Presenter, FakeListView View) Create(bool canManage = true)
    {
        var host = canManage ? new TestHost(Permissions.ProductsManage) : new TestHost(Permissions.ProductsView);
        host.Products.Items.Add(Milk);
        host.Products.Details[7] = MilkDetail;
        var presenter = host.Get<ProductListPresenter>();
        var view = new FakeListView();
        presenter.Attach(view);
        return (host, presenter, view);
    }

    [Fact]
    public void Static_texts()
    {
        Assert.Equal("Ngừng bán", ProductListPresenter.ToggleText(Milk));
        Assert.Equal("Bán lại", ProductListPresenter.ToggleText(Milk with { IsActive = false }));
        Assert.Equal("SanPham_20261114.xlsx", ProductListPresenter.ExportFileName(new DateTime(2026, 11, 14, 22, 5, 0)));
        Assert.Contains("Sữa tươi Vinamilk 180ml", ProductListPresenter.StopQuestion(Milk));
    }

    [Fact]
    public async Task Load_returns_products_or_toasts_the_error()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        Assert.Equal(new[] { Milk }, await presenter.LoadAsync());

        host.Products.FailWith = Error.Forbidden();
        Assert.Null(await presenter.LoadAsync());
        Assert.Equal(new[] { Error.Forbidden().Message }, view.Errors);
    }

    [Fact]
    public async Task Viewers_only_get_the_price_history()
    {
        var (host, presenter, view) = Create(canManage: false);
        using var _ = host;
        Assert.False(presenter.CanManage);

        await presenter.AddAsync();
        await presenter.EditAsync(Milk);
        await presenter.ToggleActiveAsync(Milk);
        await presenter.ImportAsync();
        await presenter.ExportAsync();
        presenter.ShowPriceHistory(Milk);

        Assert.Empty(view.OpenedFor);
        Assert.Empty(host.Products.Calls);
        Assert.Equal(5, view.Warnings.Count);
        Assert.Same(Milk, Assert.Single(view.HistoryFor));
    }

    [Fact]
    public async Task Edit_opens_fresh_details_then_toasts_and_reloads()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        view.EditorResult = true;

        await presenter.EditAsync(Milk);

        Assert.Equal(new[] { "get:7" }, host.Products.Calls);
        Assert.Same(MilkDetail, Assert.Single(view.OpenedFor));
        Assert.Equal(new[] { "Đã lưu sản phẩm SUA01 – Sữa tươi Vinamilk 180ml." }, view.Successes);
        Assert.Equal(1, view.Reloads);
    }

    [Fact]
    public async Task Edit_of_a_removed_product_warns_and_reloads()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        host.Products.GetFailsWith = Error.NotFound("Không tìm thấy sản phẩm.");

        await presenter.EditAsync(Milk);

        Assert.Empty(view.OpenedFor);
        Assert.Equal(new[] { "Không tìm thấy sản phẩm." }, view.Warnings);
        Assert.Equal(1, view.Reloads);
    }

    [Fact]
    public async Task Cancelled_add_does_nothing()
    {
        var (host, presenter, view) = Create();
        using var _ = host;

        await presenter.AddAsync();

        Assert.Null(Assert.Single(view.OpenedFor));
        Assert.Empty(view.Successes);
        Assert.Equal(0, view.Reloads);
    }

    [Fact]
    public async Task Stop_selling_asks_first_and_resume_does_not()
    {
        var (host, presenter, view) = Create();
        using var _ = host;

        view.ConfirmAnswer = false;
        await presenter.ToggleActiveAsync(Milk);
        Assert.Empty(host.Products.Calls);

        view.ConfirmAnswer = true;
        await presenter.ToggleActiveAsync(Milk);
        await presenter.ToggleActiveAsync(Milk with { IsActive = false });

        Assert.Equal(2, view.Questions.Count);
        Assert.Equal(new[] { "active:7:False", "active:7:True" }, host.Products.Calls);
        Assert.Equal(new[] { "Đã ngừng bán Sữa tươi Vinamilk 180ml.", "Đã bán lại Sữa tươi Vinamilk 180ml." }, view.Successes);
        Assert.Equal(2, view.Reloads);
    }

    [Fact]
    public async Task Export_saves_the_workbook_behind_the_overlay()
    {
        var (host, presenter, view) = Create();
        using var _ = host;

        await presenter.ExportAsync();

        var saved = Assert.Single(view.Saved);
        Assert.StartsWith("SanPham_", saved.Name);
        Assert.Equal(host.Products.Export, saved.Content);
        Assert.Single(view.BusyMessages);

        host.Products.FailWith = Error.Forbidden();
        await presenter.ExportAsync();
        Assert.Single(view.Saved);
        Assert.Equal(new[] { Error.Forbidden().Message }, view.Warnings);
    }

    [Fact]
    public async Task Import_reads_the_file_shows_the_summary_and_reloads()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        var path = Path.Combine(Path.GetTempPath(), $"grocerypos-import-{Guid.NewGuid():N}.xlsx");
        await File.WriteAllTextAsync(path, "rows");
        try
        {
            view.FileToImport = path;
            await presenter.ImportAsync();
        }
        finally
        {
            File.Delete(path);
        }

        Assert.Equal("rows", host.Products.ImportedText);
        Assert.Same(host.Products.Import, Assert.Single(view.Summaries));
        Assert.Equal(1, view.Reloads);
    }

    [Fact]
    public async Task Import_cancelled_or_unreadable_file()
    {
        var (host, presenter, view) = Create();
        using var _ = host;

        await presenter.ImportAsync(); // no file picked
        Assert.Empty(host.Products.Calls);

        view.FileToImport = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.xlsx");
        await presenter.ImportAsync();

        Assert.Equal(new[] { ProductListPresenter.UnreadableFile }, view.FileProblems);
        Assert.Empty(view.Summaries);
        Assert.Equal(0, view.Reloads);
    }

    [Fact]
    public async Task Units_dialog_gets_fresh_units_and_reloads_after_saving()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        var units = new ProductUnitsDto(7, "SUA01", "Sữa tươi Vinamilk 180ml", "hộp", 6_500, 8_000, []);
        host.ProductUnits.Items[7] = units;

        await presenter.EditUnitsAsync(Milk); // closed without saving
        Assert.Equal([units], view.UnitsFor);
        Assert.Equal(0, view.Reloads);

        view.EditorResult = true;
        await presenter.EditUnitsAsync(Milk);
        Assert.Equal(1, view.Reloads);
        Assert.Contains("đơn vị quy đổi", Assert.Single(view.Successes));
    }

    [Fact]
    public async Task Units_need_the_manage_permission()
    {
        var (host, presenter, view) = Create(canManage: false);
        using var _ = host;

        await presenter.EditUnitsAsync(Milk);

        Assert.Equal([ProductListPresenter.NoPermission], view.Warnings);
        Assert.Empty(view.UnitsFor);
    }

    private static readonly ProductListItem Beer = new(8, "BIA01", null, "Bia Tiger", 2, "Đồ uống", "lon", 12_500, 15_000, 10, 240, 24, true, "thùng 24");

    private static readonly ProductDetail BeerDetail = new(8, "BIA01", null, "Bia Tiger", 2, "Đồ uống", "lon", 12_500, 15_000, 10, 240, 24, true);

    private static ProductUnitsDto BeerUnitsAt(decimal sellPrice) =>
        new(8, "BIA01", "Bia Tiger", "lon", 12_500, sellPrice, [new("thùng", 24, 340_000, "CASE")]);

    [Fact]
    public async Task Cutting_the_base_price_offers_to_fix_the_pack_prices()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        host.Products.Details[8] = BeerDetail;
        host.ProductUnits.Items[8] = BeerUnitsAt(14_000); // saved with a lower price per can
        view.EditorResult = true;

        await presenter.EditAsync(Beer);

        var question = Assert.Single(view.Questions);
        Assert.Contains("Giá bán lẻ 15.000 ₫ → 14.000 ₫ / lon", question);
        Assert.Contains("mua lẻ 24 lon chỉ 336.000 ₫", question);
        Assert.Empty(view.DangerQuestions);
        Assert.Equal(8, Assert.Single(view.UnitsFor).ProductId);
        Assert.Equal(["Đã lưu sản phẩm BIA01 – Bia Tiger.", "Đã lưu đơn vị quy đổi của Bia Tiger."], view.Successes);
        Assert.Equal(1, view.Reloads);
    }

    [Fact]
    public async Task Declining_the_pack_review_keeps_the_saved_product()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        host.Products.Details[8] = BeerDetail;
        host.ProductUnits.Items[8] = BeerUnitsAt(14_000);
        view.EditorResult = true;
        view.ConfirmAnswer = false;

        await presenter.EditAsync(Beer);

        Assert.Single(view.Questions);
        Assert.Empty(view.UnitsFor);
        Assert.Equal(["Đã lưu sản phẩm BIA01 – Bia Tiger."], view.Successes);
        Assert.Equal(1, view.Reloads);
    }

    [Fact]
    public async Task Pack_at_a_loss_is_asked_in_red()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        host.Products.Details[8] = BeerDetail;
        host.ProductUnits.Items[8] = BeerUnitsAt(15_500) with { CostPrice = 14_500 };
        view.EditorResult = true;
        view.ConfirmAnswer = false;

        await presenter.EditAsync(Beer);

        Assert.Contains("không có lãi", Assert.Single(view.DangerQuestions));
    }

    [Fact]
    public async Task Packs_still_fine_after_a_small_rise_only_get_a_toast()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        host.Products.Details[8] = BeerDetail;
        host.ProductUnits.Items[8] = BeerUnitsAt(16_000);
        view.EditorResult = true;

        await presenter.EditAsync(Beer);

        Assert.Empty(view.Questions);
        Assert.Empty(view.UnitsFor);
        Assert.Contains(view.Successes, s => s.Contains("giữ nguyên, vẫn hợp lý"));
    }

    [Fact]
    public async Task Same_price_or_unreadable_units_ask_nothing()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        host.Products.Details[8] = BeerDetail;
        host.ProductUnits.Items[8] = BeerUnitsAt(15_000); // only the name was changed
        view.EditorResult = true;

        await presenter.EditAsync(Beer);
        host.ProductUnits.FailWith = Error.Forbidden();
        await presenter.EditAsync(Beer);

        Assert.Empty(view.Questions);
        Assert.Equal(2, view.Successes.Count);
        Assert.Equal(2, view.Reloads);
    }

    [Fact]
    public void In_tem_ma_vach_opens_with_the_selected_product_or_an_empty_list_even_without_manage()
    {
        var (_, presenter, view) = Create(canManage: false);

        presenter.PrintLabels(Milk);
        presenter.PrintLabels(null);

        Assert.Equal([[7], []], view.LabelsFor.Select(ids => ids.ToArray()));
    }
}
