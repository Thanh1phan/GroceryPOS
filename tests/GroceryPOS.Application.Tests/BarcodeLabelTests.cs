using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Catalog.Labels;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Tests.Fakes;
using GroceryPOS.Domain.Auditing;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Identity;

namespace GroceryPOS.Application.Tests;

public class EanSymbolTests
{
    // Reference patterns from the python-barcode library (independent implementation).
    [Theory]
    [InlineData("5901234123457", "10100010110100111011001100100110111101001110101010110011011011001000010101110010011101000100101")]
    [InlineData("2000000000015", "10100011010001101010011101001110001101010011101010111001011100101110010111001011001101001110101")]
    [InlineData("8934673123457", "10100010110100001010001100001010010001011110101010110011011011001000010101110010011101000100101")]
    [InlineData("96385074", "1010001011010111101111010110111010101001110111001010001001011100101")]
    public void Encodes_EAN13_and_EAN8_module_for_module(string code, string pattern)
    {
        var symbol = EanSymbol.TryEncode(code);
        Assert.NotNull(symbol);
        Assert.Equal(pattern, symbol.Pattern);
        Assert.Equal(code.Length == 13 ? 95 : 67, symbol.Width);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("5901234123458")]   // wrong check digit
    [InlineData("036000291452")]    // UPC-A: printed as text (scanners would send a leading 0 for an EAN-13 of it)
    [InlineData("NOIBO-001")]
    [InlineData("123")]
    public void Other_codes_are_not_encoded(string? code) => Assert.Null(EanSymbol.TryEncode(code));

    [Fact]
    public void Guards_bars_and_text_are_where_EAN_puts_them()
    {
        var symbol = EanSymbol.TryEncode(" 8934673123457 ")!;
        Assert.Equal("8934673123457", symbol.Code);
        Assert.True(symbol.IsGuard(0) && symbol.IsGuard(2) && symbol.IsGuard(46) && symbol.IsGuard(94));
        Assert.False(symbol.IsGuard(3) || symbol.IsGuard(91));
        Assert.Equal(("8", "934673", "123457"), symbol.Text);
        Assert.Equal(("", "9638", "5074"), EanSymbol.TryEncode("96385074")!.Text);

        // Runs cover exactly the black modules.
        var black = symbol.Bars().Sum(b => b.Length);
        Assert.Equal(symbol.Pattern.Count(c => c == '1'), black);
        Assert.Equal((0, 1), symbol.Bars().First());
        Assert.Equal((94, 1), symbol.Bars().Last());
    }
}

public class LabelSheetPlannerTests
{
    private static LabelItem Item(int id, string? barcode = null) => new(id, $"SP{id}", $"Sản phẩm {id}", "cái", 12_500, barcode);

    [Fact]
    public void Layouts_fit_their_paper()
    {
        foreach (var layout in LabelLayout.All)
        {
            var (x, y) = layout.Origin(layout.PerPage - 1);
            Assert.True(x + layout.LabelWidthMm <= layout.PageWidthMm + 0.001, layout.Name);
            Assert.True(y + layout.LabelHeightMm <= layout.PageHeightMm + 0.001, layout.Name);
        }

        Assert.Equal(45, LabelLayout.A4.PerPage);
        Assert.Equal(1, LabelLayout.Roll.PerPage);
        Assert.Equal((5d, 13.5d), LabelLayout.A4.Origin(0));
        Assert.Equal((45d, 43.5d), LabelLayout.A4.Origin(6)); // row 1, column 1
        Assert.True(LabelLayout.A4.DrawCutGuides);
        Assert.False(LabelLayout.Roll.DrawCutGuides);
        Assert.Throws<ArgumentOutOfRangeException>(() => LabelLayout.A4.Origin(45));
    }

    [Fact]
    public void Copies_are_placed_in_order_across_pages()
    {
        var plan = LabelSheetPlanner.Plan(LabelLayout.A4, [(Item(1), 40), (Item(2), 10)]);

        Assert.Equal(50, plan.Labels.Count);
        Assert.Equal(2, plan.PageCount);
        Assert.All(plan.Labels.Take(40), l => Assert.Equal(1, l.Item.ProductId));
        Assert.Equal((1, 0), (plan.Labels[45].Page, plan.Labels[45].Slot));
        Assert.Equal(45, plan.OnPage(0).Count());
        Assert.Equal(5, plan.OnPage(1).Count());
    }

    [Fact]
    public void A_partly_used_sheet_starts_at_the_chosen_slot_and_a_roll_ignores_it()
    {
        var sheet = LabelSheetPlanner.Plan(LabelLayout.A4, [(Item(1), 3)], startSlot: 43);
        Assert.Equal([43, 44, 0], sheet.Labels.Select(l => l.Slot));
        Assert.Equal([0, 0, 1], sheet.Labels.Select(l => l.Page));
        Assert.Equal(43, sheet.SkippedSlots);

        Assert.Equal(44, LabelSheetPlanner.Plan(LabelLayout.A4, [(Item(1), 1)], startSlot: 99).Labels[0].Slot);
        Assert.Equal(0, LabelSheetPlanner.Plan(LabelLayout.A4, [(Item(1), 1)], startSlot: -5).Labels[0].Slot);

        var roll = LabelSheetPlanner.Plan(LabelLayout.Roll, [(Item(1), 3)], startSlot: 10);
        Assert.Equal(3, roll.PageCount);
        Assert.All(roll.Labels, l => Assert.Equal((0d, 0d), (l.X, l.Y)));
        Assert.Equal(0, roll.SkippedSlots);
    }

    [Fact]
    public void Empty_zero_and_too_many_copies()
    {
        var empty = LabelSheetPlanner.Plan(LabelLayout.A4, [], startSlot: 10);
        Assert.Equal((0, 0, 0), (empty.Labels.Count, empty.PageCount, empty.SkippedSlots));
        Assert.Empty(LabelSheetPlanner.Plan(LabelLayout.A4, [(Item(1), 0)]).Labels);

        Assert.Throws<ArgumentOutOfRangeException>(() => LabelSheetPlanner.Plan(LabelLayout.A4, [(Item(1), -1)]));
        Assert.Throws<ArgumentOutOfRangeException>(() => LabelSheetPlanner.Plan(LabelLayout.A4, [(Item(1), LabelSheetPlanner.MaxCopiesPerProduct + 1)]));
        var many = Enumerable.Range(1, 11).Select(i => (Item(i), LabelSheetPlanner.MaxCopiesPerProduct));
        Assert.Throws<ArgumentOutOfRangeException>(() => LabelSheetPlanner.Plan(LabelLayout.A4, many));
        Assert.Equal(5000, LabelSheetPlanner.Plan(LabelLayout.A4, many.Take(10)).Labels.Count);
    }

    [Fact]
    public void Label_text_price_and_bars()
    {
        var ean = Item(1, "8934673123457");
        Assert.Equal("12.500 ₫", ean.PriceText);
        Assert.NotNull(ean.Symbol);
        Assert.Equal("8934673123457", ean.CodeText);

        var internalCode = Item(2, "NOIBO-1");
        Assert.Null(internalCode.Symbol);
        Assert.Equal("NOIBO-1", internalCode.CodeText);

        var none = Item(3);
        Assert.Null(none.Symbol);
        Assert.Equal("SP3", none.CodeText);
    }
}

public class BarcodeLabelServiceTests
{
    private readonly InMemoryProductRepository _products = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly UserSessionStore _session = new();
    private readonly RecordingAuditService _audit = new();
    private readonly FakeClock _clock = new();

    public BarcodeLabelServiceTests() => SignIn(Permissions.ProductsView, Permissions.ProductsManage);

    private BarcodeLabelService CreateSut() => new(_products, _uow, _session, _audit);

    private void SignIn(params string[] permissions) =>
        _session.SignIn(new UserSession(1, "admin", "Quản trị viên", SystemRoles.Admin, permissions.ToHashSet(), _clock.Now));

    private Product Add(string code, string name, string? barcode = null, bool active = true)
    {
        var product = new Product(code, name, 1, "cái", 10_000, 12_000);
        product.SetBarcode(barcode);
        if (!active)
        {
            product.Deactivate();
        }

        _products.Add(product);
        return product;
    }

    [Fact]
    public async Task Assigns_the_next_codes_in_the_given_order_and_keeps_existing_barcodes()
    {
        var rice = Add("GAO01", "Gạo ST25");
        var milk = Add("SUA01", "Sữa", "8934673123457");
        var cake = Add("BANH01", "Bánh bò");
        var old = Add("KEO01", "Kẹo lạc", InStoreBarcode.Create(5));

        var result = await CreateSut().AssignInStoreBarcodesAsync([cake.Id, milk.Id, rice.Id, cake.Id, 999]);

        Assert.True(result.IsSuccess);
        Assert.Equal([(cake.Id, InStoreBarcode.Create(6)), (rice.Id, InStoreBarcode.Create(7))], result.Value.Select(a => (a.ProductId, a.Barcode)));
        Assert.Equal(InStoreBarcode.Create(6), cake.Barcode);
        Assert.Equal(InStoreBarcode.Create(7), rice.Barcode);
        Assert.Equal("8934673123457", milk.Barcode);
        Assert.Equal(InStoreBarcode.Create(5), old.Barcode);
        Assert.Equal(1, _uow.SaveCount);
        Assert.Equal(2, _audit.Entries.Count(e => e.Action == AuditActions.ProductUpdated && e.Details!.StartsWith("Tạo mã vạch nội bộ 20", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Pack_unit_barcodes_count_so_a_code_is_never_handed_out_twice()
    {
        var beer = Add("BIA01", "Bia");
        beer.SetUnits([new ProductUnitSpec("thùng", 24, 300_000, InStoreBarcode.Create(9))]);
        var rice = Add("GAO01", "Gạo");

        var suggestion = await CreateSut().SuggestInStoreBarcodeAsync();
        var assigned = await CreateSut().AssignInStoreBarcodesAsync([rice.Id]);

        Assert.Equal(InStoreBarcode.Create(10), suggestion.Value);
        Assert.Equal(InStoreBarcode.Create(10), assigned.Value.Single().Barcode);
        Assert.Equal(InStoreBarcode.Create(11), (await CreateSut().SuggestInStoreBarcodeAsync()).Value);
    }

    [Fact]
    public async Task Nothing_to_assign_saves_nothing()
    {
        var milk = Add("SUA01", "Sữa", "8934673123457");

        var result = await CreateSut().AssignInStoreBarcodesAsync([milk.Id, 42]);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value);
        Assert.Equal(0, _uow.SaveCount);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task Assigning_and_suggesting_need_products_manage_reading_needs_products_view()
    {
        var rice = Add("GAO01", "Gạo");
        SignIn(Permissions.ProductsView);

        var assign = await CreateSut().AssignInStoreBarcodesAsync([rice.Id]);
        var suggest = await CreateSut().SuggestInStoreBarcodeAsync();
        Assert.Equal(("forbidden", BarcodeLabelService.AssignNotAllowed), (assign.Error.Code, assign.Error.Message));
        Assert.Equal("forbidden", suggest.Error.Code);
        Assert.Null(rice.Barcode);
        Assert.Equal(0, _uow.SaveCount);
        Assert.True((await CreateSut().GetProductsAsync([rice.Id])).IsSuccess);

        SignIn(Permissions.SalesCreate);
        Assert.Equal("forbidden", (await CreateSut().GetProductsAsync([rice.Id])).Error.Code);
        Assert.Equal("forbidden", (await CreateSut().FindAsync("GAO01")).Error.Code);
        Assert.Equal("forbidden", (await CreateSut().ListWithoutBarcodeAsync()).Error.Code);

        _session.SignOut();
        Assert.Equal("auth.required", (await CreateSut().AssignInStoreBarcodesAsync([rice.Id])).Error.Code);
    }

    [Fact]
    public async Task Used_up_range_is_reported_not_thrown()
    {
        Add("X", "Đã có mã cuối", InStoreBarcode.Create(InStoreBarcode.MaxSequence));
        var rice = Add("GAO01", "Gạo");

        var result = await CreateSut().AssignInStoreBarcodesAsync([rice.Id]);

        Assert.Equal("barcode.in_store_exhausted", result.Error.Code);
        Assert.Null(rice.Barcode);
        Assert.Equal(0, _uow.SaveCount);
        Assert.Equal("barcode.in_store_exhausted", (await CreateSut().SuggestInStoreBarcodeAsync()).Error.Code);
    }

    [Fact]
    public async Task Reads_products_fresh_in_the_order_asked()
    {
        var a = Add("A1", "Ăn vặt", "8934673123457");
        var b = Add("B1", "Bột giặt");
        var stopped = Add("C1", "Cà phê", active: false);

        var products = await CreateSut().GetProductsAsync([b.Id, 77, a.Id, b.Id]);
        Assert.Equal([b.Id, a.Id], products.Value.Select(p => p.Id));
        Assert.Equal(12_000m, products.Value[0].SellPrice);

        var found = await CreateSut().FindAsync(" 8934673123457 ");
        Assert.Equal(a.Id, found.Value.Id);
        Assert.Equal(b.Id, (await CreateSut().FindAsync("B1")).Value.Id);
        Assert.Equal("not_found", (await CreateSut().FindAsync("bot giat")).Error.Code);
        Assert.Equal("validation", (await CreateSut().FindAsync("  ")).Error.Code);
        Assert.False((await CreateSut().FindAsync("C1")).Value.IsActive);

        var without = await CreateSut().ListWithoutBarcodeAsync();
        Assert.Equal([b.Id], without.Value.Select(p => p.Id)); // stopped products are left out
    }

    [Fact]
    public async Task Products_without_barcode_are_sorted_by_Vietnamese_name()
    {
        Add("3", "Đường");
        Add("1", "Bánh");
        Add("2", "Dầu ăn");

        var names = (await CreateSut().ListWithoutBarcodeAsync()).Value.Select(p => p.Name);

        Assert.Equal(["Bánh", "Dầu ăn", "Đường"], names);
    }
}
