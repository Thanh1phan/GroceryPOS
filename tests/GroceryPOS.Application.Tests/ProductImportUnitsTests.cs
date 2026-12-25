using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Catalog;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Tests.Fakes;
using GroceryPOS.Domain.Auditing;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Identity;

namespace GroceryPOS.Application.Tests;

/// <summary>The "Đơn vị quy đổi" column of the product Excel sheet (import and export).</summary>
public class ProductImportUnitsTests
{
    private readonly InMemoryProductRepository _products = new();
    private readonly InMemoryCategoryRepository _categories = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly UserSessionStore _session = new();
    private readonly RecordingAuditService _audit = new();
    private readonly FakeClock _clock = new();
    private readonly FakeTranscoder _transcoder = new();
    private readonly Category _category = new("Đồ uống");

    public ProductImportUnitsTests()
    {
        _categories.Add(_category);
        SignIn(Permissions.ProductsView, Permissions.ProductsManage, Permissions.PricesChange);
    }

    private ProductService Products => new(_products, _categories, new InMemoryPriceHistoryRepository(), _uow, _session, _audit, _clock);

    private ProductImportExportService CreateSut() =>
        new(Products, _products, new ProductUnitService(_products, _uow, _session, _audit), _categories, _transcoder, _session, _audit, _uow);

    private void SignIn(params string[] permissions) =>
        _session.SignIn(new UserSession(1, "admin", "Quản trị viên", SystemRoles.Admin, permissions.ToHashSet(), _clock.Now));

    private ProductImportRow Row(string code, string? units, decimal sell = 15_000, int rowNumber = 2, string? barcode = null) =>
        new(rowNumber, code, barcode, "Bia Tiger", _category.Name, "lon", 12_500, sell, VatRate.Ten, 24, true, units);

    private async Task<Product> AddBeerAsync(string code, params ProductUnitSpec[] units)
    {
        await Products.CreateAsync(new SaveProductRequest(code, null, "Bia Tiger", _category.Id, "lon", 12_500, 15_000, VatRate.Ten, 24));
        var product = _products.All.Single(p => p.Code == code);
        product.SetUnits(units);
        return product;
    }

    private Product Get(string code) => _products.All.Single(p => p.Code == code);

    private static string Units(Product product) =>
        ProductUnitsCell.Format(product.Units.Select(u => new ProductUnitInput(u.Name, u.Factor, u.SellPrice, u.Barcode)));

    private async Task<ImportSummary> ImportAsync()
    {
        var result = await CreateSut().ImportAsync(Stream.Null);
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        return result.Value;
    }

    [Fact]
    public async Task A_new_product_is_created_with_its_packs()
    {
        _transcoder.RowsToReturn.Add(Row("BIA01", "thùng:24:340000:8934588012341; lốc:6:88000"));

        var summary = await ImportAsync();

        var row = Assert.Single(summary.Rows);
        Assert.Equal(ImportRowOutcome.Created, row.Outcome);
        Assert.True(row.UnitsChanged);
        Assert.Null(row.Message);
        Assert.Equal(1, summary.UnitsChanged);
        Assert.Equal("lốc:6:88000; thùng:24:340000:8934588012341", Units(Get("BIA01")));
        Assert.Contains(AuditActions.ProductUnitsChanged, _audit.Actions);
    }

    [Fact]
    public async Task An_existing_products_packs_are_replaced_and_price_changes_audited()
    {
        await AddBeerAsync("BIA01", new ProductUnitSpec("thùng", 24, 340_000), new ProductUnitSpec("lốc", 6, 88_000));
        _transcoder.RowsToReturn.Add(Row("BIA01", "thùng:24:330000"));

        var summary = await ImportAsync();

        Assert.Equal(ImportRowOutcome.Updated, Assert.Single(summary.Rows).Outcome);
        Assert.Equal("thùng:24:330000", Units(Get("BIA01")));
        Assert.Contains(_audit.Entries, e => e.Action == AuditActions.PriceChanged && e.Details!.Contains("thùng 340000 → 330000"));
        Assert.Contains(_audit.Entries, e => e.Action == AuditActions.ProductImported && e.Details!.Contains("đổi đơn vị quy đổi 1"));
    }

    [Fact]
    public async Task A_blank_cell_or_missing_column_keeps_the_packs()
    {
        await AddBeerAsync("BIA01", new ProductUnitSpec("thùng", 24, 340_000));
        _transcoder.RowsToReturn.Add(Row("BIA01", units: null));

        var summary = await ImportAsync();

        Assert.False(Assert.Single(summary.Rows).UnitsChanged);
        Assert.Equal("thùng:24:340000", Units(Get("BIA01")));
        Assert.DoesNotContain(AuditActions.ProductUnitsChanged, _audit.Actions);
    }

    [Fact]
    public async Task The_same_packs_as_before_change_nothing()
    {
        await AddBeerAsync("BIA01", new ProductUnitSpec("thùng", 24, 340_000), new ProductUnitSpec("lốc", 6, 88_000));
        _transcoder.RowsToReturn.Add(Row("BIA01", "Thùng:24:340.000; lốc:6:88k"));

        var summary = await ImportAsync();

        Assert.False(Assert.Single(summary.Rows).UnitsChanged);
        Assert.DoesNotContain(AuditActions.ProductUnitsChanged, _audit.Actions);
    }

    [Fact]
    public async Task A_dash_removes_every_pack()
    {
        await AddBeerAsync("BIA01", new ProductUnitSpec("thùng", 24, 340_000));
        _transcoder.RowsToReturn.Add(Row("BIA01", "-"));

        var summary = await ImportAsync();

        Assert.True(Assert.Single(summary.Rows).UnitsChanged);
        Assert.Empty(Get("BIA01").Units);
    }

    [Fact]
    public async Task A_bad_cell_fails_its_row_before_anything_of_it_is_written()
    {
        await AddBeerAsync("BIA01", new ProductUnitSpec("thùng", 24, 340_000));
        _transcoder.RowsToReturn.Add(Row("BIA01", "thùng:24:12,5", sell: 16_000));
        _transcoder.RowsToReturn.Add(Row("BIA02", "lốc:6:88000", rowNumber: 3));

        var summary = await ImportAsync();

        var failed = summary.Rows.Single(r => r.RowNumber == 2);
        Assert.Equal(ImportRowOutcome.Failed, failed.Outcome);
        Assert.Contains("Giá bán của \"thùng\" không hợp lệ", failed.Message);
        Assert.Equal(15_000m, Get("BIA01").SellPrice); // the new base price of the failed row was not saved
        Assert.Equal("thùng:24:340000", Units(Get("BIA01")));
        Assert.Equal(ImportRowOutcome.Created, summary.Rows.Single(r => r.RowNumber == 3).Outcome);
    }

    [Fact]
    public async Task A_new_product_with_a_bad_cell_is_not_created()
    {
        _transcoder.RowsToReturn.Add(Row("BIA01", "lon:24:340000"));

        var summary = await ImportAsync();

        Assert.Contains("đã là đơn vị tính", Assert.Single(summary.Rows).Message);
        Assert.Empty(_products.All);
    }

    [Fact]
    public async Task Pack_prices_without_prices_change_reject_the_whole_file()
    {
        await AddBeerAsync("BIA01", new ProductUnitSpec("thùng", 24, 340_000));
        _transcoder.RowsToReturn.Add(Row("BIA02", null, rowNumber: 2));
        _transcoder.RowsToReturn.Add(Row("BIA01", "thùng:24:330000", rowNumber: 3));
        SignIn(Permissions.ProductsView, Permissions.ProductsManage);

        var result = await CreateSut().ImportAsync(Stream.Null);

        Assert.Equal("forbidden", result.Error.Code);
        Assert.Single(_products.All); // BIA02 was never written
        Assert.Equal("thùng:24:340000", Units(Get("BIA01")));
    }

    [Fact]
    public async Task A_new_product_with_packs_needs_prices_change_too()
    {
        _transcoder.RowsToReturn.Add(Row("BIA01", "thùng:24:340000"));
        SignIn(Permissions.ProductsView, Permissions.ProductsManage);

        var result = await CreateSut().ImportAsync(Stream.Null);

        Assert.Equal("forbidden", result.Error.Code);
        Assert.Empty(_products.All);
    }

    [Fact]
    public async Task Without_prices_change_a_re_import_of_unchanged_packs_or_a_new_barcode_or_removal_is_allowed()
    {
        await AddBeerAsync("BIA01", new ProductUnitSpec("thùng", 24, 340_000));
        await AddBeerAsync("BIA02", new ProductUnitSpec("thùng", 24, 340_000));
        await AddBeerAsync("BIA03", new ProductUnitSpec("thùng", 24, 340_000));
        _transcoder.RowsToReturn.Add(Row("BIA01", "thùng:24:340000", rowNumber: 2));
        _transcoder.RowsToReturn.Add(Row("BIA02", "thùng:24:340000:8934588012341", rowNumber: 3));
        _transcoder.RowsToReturn.Add(Row("BIA03", "-", rowNumber: 4));
        SignIn(Permissions.ProductsView, Permissions.ProductsManage);

        var summary = await ImportAsync();

        Assert.Equal(0, summary.Failed);
        Assert.Equal("8934588012341", Assert.Single(Get("BIA02").Units).Barcode);
        Assert.Empty(Get("BIA03").Units);
    }

    [Fact]
    public async Task A_pack_barcode_owned_by_another_product_fails_the_row()
    {
        await Products.CreateAsync(new SaveProductRequest("NUOC01", "8934588012341", "Nước suối", _category.Id, "chai", 3_000, 5_000, VatRate.Ten, 24));
        _transcoder.RowsToReturn.Add(Row("BIA01", "thùng:24:340000:8934588012341"));

        var summary = await ImportAsync();

        var row = Assert.Single(summary.Rows);
        Assert.Equal(ImportRowOutcome.Failed, row.Outcome);
        Assert.Contains("đang dùng cho sản phẩm NUOC01", row.Message);
        Assert.DoesNotContain(_products.All, p => p.Code == "BIA01");
    }

    [Fact]
    public async Task A_later_row_cannot_take_a_pack_barcode_set_by_an_earlier_row()
    {
        _transcoder.RowsToReturn.Add(Row("BIA01", "thùng:24:340000:8934588012341", rowNumber: 2));
        _transcoder.RowsToReturn.Add(Row("BIA02", null, rowNumber: 3, barcode: "8934588012341"));

        var summary = await ImportAsync();

        Assert.Equal(ImportRowOutcome.Created, summary.Rows.Single(r => r.RowNumber == 2).Outcome);
        Assert.Equal(ImportRowOutcome.Failed, summary.Rows.Single(r => r.RowNumber == 3).Outcome);
    }

    [Fact]
    public async Task A_pack_typed_at_a_loss_is_saved_but_flagged_in_amber()
    {
        _transcoder.RowsToReturn.Add(Row("BIA01", "thùng:24:299000"));

        var summary = await ImportAsync();

        var row = Assert.Single(summary.Rows);
        Assert.Equal(ImportRowOutcome.Created, row.Outcome);
        Assert.True(row.NeedsPackReview);
        Assert.Contains("thùng 299.000 ₫ không có lãi", row.Message);
        Assert.Equal(1, summary.PackReviews);
        Assert.Equal("thùng:24:299000", Units(Get("BIA01")));
    }

    [Fact]
    public async Task New_base_price_and_matching_new_pack_price_in_one_row_need_no_review()
    {
        await AddBeerAsync("BIA01", new ProductUnitSpec("thùng", 24, 340_000));
        _transcoder.RowsToReturn.Add(Row("BIA01", "thùng:24:320000", sell: 14_000)); // can down, case follows

        var summary = await ImportAsync();

        var row = Assert.Single(summary.Rows);
        Assert.False(row.NeedsPackReview);
        Assert.Equal(14_000m, Get("BIA01").SellPrice);
        Assert.Equal("thùng:24:320000", Units(Get("BIA01")));
    }

    [Fact]
    public async Task Export_writes_the_packs_of_each_product_that_has_any()
    {
        var beer = await AddBeerAsync("BIA01", new ProductUnitSpec("thùng", 24, 340_000, "8934588012341"), new ProductUnitSpec("lốc", 6, 88_000));
        await AddBeerAsync("BIA02");

        var result = await CreateSut().ExportAsync();

        Assert.True(result.IsSuccess);
        var cells = _transcoder.ExportedUnitCells!;
        Assert.Equal("lốc:6:88000; thùng:24:340000:8934588012341", cells[beer.Id]);
        Assert.Single(cells);
    }
}
