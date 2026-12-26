using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Reports;
using GroceryPOS.Application.Sales;
using GroceryPOS.Application.Tests.Fakes;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Application.Tests;

/// <summary>Trả hàng: single cans (lon) back from an invoice line sold by the case (thùng of 24), service end to end.</summary>
public class ReturnBaseUnitServiceTests
{
    private readonly InMemorySaleRepository _sales = new();
    private readonly InMemorySaleReturnRepository _returns = new();
    private readonly InMemoryProductRepository _products = new();
    private readonly InMemoryCategoryRepository _categories = new();
    private readonly InMemoryCustomerRepository _customers = new();
    private readonly InMemoryStockMovementRepository _movements = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly UserSessionStore _session = new();
    private readonly RecordingAuditService _audit = new();
    private readonly FakeClock _clock = new();
    private readonly Product _beer;

    public ReturnBaseUnitServiceTests()
    {
        _categories.Add(new Category("Bia"));
        _beer = new Product("BIA01", "Bia Tiger", 1, "lon", costPrice: 12_500, sellPrice: 15_000, VatRate.Ten);
        _beer.SetBarcode("BEER-CAN");
        _beer.SetUnits([new("thùng", 24, 340_000, "BEER-CASE"), new("lốc", 6, 88_000)]);
        _beer.AdjustStock(100);
        _products.Add(_beer);
        _session.SignIn(new UserSession(7, "thungan", "Trần Thị B", SystemRoles.Cashier, Permissions.All.ToHashSet(), _clock.Now));
    }

    private ReturnService Returns() => new(_sales, _returns, _products, _movements, _customers, _uow, _session, _audit, _clock);

    /// <summary>Sells 2 thùng (680.000 ₫, stock 100 → 52).</summary>
    private async Task<Sale> SellTwoCasesAsync()
    {
        var lookup = new PosLookupService(_products, _customers);
        var cart = new PosCart();
        cart.Add((await lookup.FindForScanAsync("BEER-CASE")).Value, 2);
        var checkout = new CheckoutService(
            _sales, _products, _movements, _customers, new InvoiceNumberGenerator(_sales), _uow, _session, _audit, _clock);
        var result = await checkout.CheckoutAsync(cart.BuildRequest().Value);
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        return _sales.All.Single(s => s.Id == result.Value.SaleId);
    }

    [Fact]
    public async Task Invoice_lines_sold_by_the_case_offer_returns_in_cans()
    {
        var sale = await SellTwoCasesAsync();

        var line = Assert.Single((await Returns().GetReturnableAsync(sale.Code)).Value.Lines);

        Assert.Equal((24, "lon"), (line.UnitFactor, line.BaseUnit));
        Assert.True(line.CanReturnInBaseUnit);
        Assert.Equal((48m, 48m, 0m), (line.SoldBaseQuantity, line.RemainingBaseQuantity, line.ReturnedBaseQuantity));
    }

    [Fact]
    public async Task Five_cans_go_back_into_stock_at_the_can_cost_and_refund_their_share()
    {
        var sale = await SellTwoCasesAsync();

        var result = await Returns().CreateAsync(new CreateReturnRequest(
            sale.Id, [new ReturnLineInput(sale.Lines[0].Id, 5, InBaseUnit: true)], "Lon móp"));

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(70_833m, result.Value.RefundTotal);
        var slipLine = Assert.Single(result.Value.Lines);
        Assert.Equal(("lon", 5m), (slipLine.Unit, slipLine.Quantity));
        Assert.Equal(57m, _beer.StockQuantity);
        var movement = _movements.All[^1];
        Assert.Equal((5m, 12_500m), (movement.Quantity, movement.UnitCost));

        var reloaded = Assert.Single((await Returns().GetReturnableAsync(sale.Code)).Value.Lines);
        Assert.Equal((43m, 5m), (reloaded.RemainingBaseQuantity, reloaded.ReturnedBaseQuantity));
        Assert.Equal(680_000m - 70_833m, reloaded.RemainingRefund);

        var day = StoreCalendar.DateOf(_clock.Now, TimeSpan.FromHours(7));
        var reports = new ReportService(_sales, _returns, _products, _categories, _session, _clock);
        var row = Assert.Single((await reports.GetBestSellersAsync(new BestSellerQuery(new ReportPeriod(day, day)))).Value.Rows);
        Assert.Equal((43m, 609_167m), (row.Quantity, row.Revenue));
    }

    [Fact]
    public async Task The_sheet_preview_equals_the_refund_and_stock_reconciles_after_cans_then_the_rest()
    {
        var sale = await SellTwoCasesAsync();
        var sheet = new ReturnSheet((await Returns().GetReturnableAsync(sale.Code)).Value);
        var lineId = sheet.Lines[0].SaleLineId;
        sheet.ToggleUnit(lineId);
        sheet.SetQuantity(lineId, 7);
        sheet.SetReason("Lon móp");
        var preview = sheet.RefundTotal;

        var first = await Returns().CreateAsync(sheet.BuildRequest().Value);

        Assert.Equal(preview, first.Value.RefundTotal);
        var rest = new ReturnSheet((await Returns().GetReturnableAsync(sale.Code)).Value);
        rest.ReturnAll();
        Assert.True(rest.Lines[0].InBaseUnit); // 41 lon is not whole cases
        Assert.Equal(41m, rest.Lines[0].Quantity);
        rest.SetReason("Khách đổi ý");
        var second = await Returns().CreateAsync(rest.BuildRequest().Value);

        Assert.Equal(680_000m, first.Value.RefundTotal + second.Value.RefundTotal);
        Assert.True(second.Value.SaleFullyReturned);
        Assert.Equal(100m, _beer.StockQuantity);
        Assert.Equal(0m, _movements.All.Sum(m => m.Quantity)); // −48 sold, +7 and +41 back
        Assert.Equal(48m, _movements.All.Where(m => m.Quantity > 0).Sum(m => m.Quantity));
    }

    [Fact]
    public async Task More_cans_than_are_left_are_refused_and_change_nothing()
    {
        var sale = await SellTwoCasesAsync();
        await Returns().CreateAsync(new CreateReturnRequest(sale.Id, [new ReturnLineInput(sale.Lines[0].Id, 1)], "Móp"));

        var result = await Returns().CreateAsync(new CreateReturnRequest(
            sale.Id, [new ReturnLineInput(sale.Lines[0].Id, 25, InBaseUnit: true)], "Móp"));

        Assert.True(result.IsFailure);
        Assert.Contains("tối đa 24 lon", result.Error.Message);
        Assert.Equal(76m, _beer.StockQuantity);
        Assert.Equal(24m, sale.Lines[0].ReturnedBaseQuantity);
    }

    [Fact]
    public async Task Cans_cannot_be_returned_when_the_product_left_the_catalogue()
    {
        var sale = await SellTwoCasesAsync();
        _products.Remove(_beer);

        var line = Assert.Single((await Returns().GetReturnableAsync(sale.Code)).Value.Lines);
        var result = await Returns().CreateAsync(new CreateReturnRequest(
            sale.Id, [new ReturnLineInput(sale.Lines[0].Id, 5, InBaseUnit: true)], "Móp"));

        Assert.False(line.CanReturnInBaseUnit);
        Assert.True(result.IsFailure);
        Assert.Contains("Vui lòng trả theo thùng", result.Error.Message);
        Assert.Equal(0m, sale.Lines[0].ReturnedBaseQuantity);
    }

    [Fact]
    public async Task A_cashier_without_the_return_permission_cannot_return_cans()
    {
        var sale = await SellTwoCasesAsync();
        _session.SignIn(new UserSession(8, "kho", "Kho", SystemRoles.Storekeeper, new HashSet<string>(), _clock.Now));

        var result = await Returns().CreateAsync(new CreateReturnRequest(
            sale.Id, [new ReturnLineInput(sale.Lines[0].Id, 5, InBaseUnit: true)], "Móp"));

        Assert.True(result.IsFailure);
        Assert.Equal(52m, _beer.StockQuantity);
    }
}

/// <summary><see cref="ReturnSheet"/> on a line sold by the case: picks in thùng or lon, Ctrl+U, clamps and carry-over.</summary>
public class ReturnSheetBaseUnitTests
{
    /// <summary>2 thùng Tiger (680.000 ₫) with <paramref name="returnedCans"/> already back, and 4 hộp sữa (40.000 ₫).</summary>
    private static ReturnableSaleDto Sale(decimal returnedCans = 0, string? baseUnit = "lon")
    {
        var remaining = 48 - returnedCans;
        var beerRefund = remaining == 48 ? 680_000m : remaining == 0 ? 0 : Math.Round(680_000m * remaining / 48);
        return new(
            1, "HD261226-0001", DateTimeOffset.UnixEpoch, null, null, 720_000, 0, 0, 0, true, true,
            [
                new ReturnableLineDto(11, 1, "BIA01", "Bia Tiger", "thùng", 2, returnedCans / 24, remaining / 24, 680_000, beerRefund, 24, baseUnit, remaining),
                new ReturnableLineDto(12, 2, "SUA01", "Sữa", "hộp", 4, 0, 4, 40_000, 40_000),
            ]);
    }

    [Fact]
    public void Ctrl_U_turns_the_pick_into_cans_and_back_keeping_the_goods()
    {
        var sheet = new ReturnSheet(Sale());
        sheet.SetQuantity(11, 1);

        Assert.Null(sheet.ToggleUnit(11));
        var line = sheet.LineOf(11);
        Assert.Equal((true, 24m, "lon"), (line.InBaseUnit, line.Quantity, line.ReturnUnit));

        Assert.Null(sheet.ToggleUnit(11));
        Assert.Equal((false, 1m, "thùng"), (line.InBaseUnit, line.Quantity, line.ReturnUnit));
    }

    [Fact]
    public void Loose_cans_that_do_not_make_a_case_are_dropped_with_a_note_when_switching_to_cases()
    {
        var sheet = new ReturnSheet(Sale());
        sheet.ToggleUnit(11);
        sheet.SetQuantity(11, 30);

        var note = sheet.ToggleUnit(11);

        Assert.Equal(1m, sheet.LineOf(11).Quantity);
        Assert.Contains("bỏ 6 lon lẻ", note);
    }

    [Fact]
    public void Switching_to_cases_is_refused_when_fewer_cans_than_a_case_are_left()
    {
        var sheet = new ReturnSheet(Sale(returnedCans: 29));
        sheet.ToggleLine(11);

        var note = sheet.ToggleUnit(11);

        Assert.True(sheet.LineOf(11).InBaseUnit);
        Assert.Equal(19m, sheet.LineOf(11).Quantity);
        Assert.Equal("Chỉ còn trả được 19 lon, chưa đủ 1 thùng.", note);
    }

    [Fact]
    public void Ctrl_U_on_a_line_without_packs_changes_nothing()
    {
        var sheet = new ReturnSheet(Sale());
        sheet.SetQuantity(12, 2);

        var note = sheet.ToggleUnit(12);

        Assert.Contains("không có đơn vị lẻ", note);
        Assert.Equal((false, 2m), (sheet.LineOf(12).InBaseUnit, sheet.LineOf(12).Quantity));
    }

    [Fact]
    public void Half_a_case_typed_becomes_twelve_cans()
    {
        var sheet = new ReturnSheet(Sale());

        sheet.SetQuantity(11, 0.5m);

        var line = sheet.LineOf(11);
        Assert.Equal((true, 12m, 12m), (line.InBaseUnit, line.Quantity, line.BaseQuantity));
        Assert.Equal(170_000m, line.Refund);
    }

    [Fact]
    public void Cases_beyond_the_whole_cases_left_are_clamped_to_the_cans_left()
    {
        var sheet = new ReturnSheet(Sale(returnedCans: 19)); // 1 thùng 5 lon left
        sheet.SetQuantity(11, 1);

        sheet.Step(11, 1);

        var line = sheet.LineOf(11);
        Assert.Equal((true, 29m), (line.InBaseUnit, line.Quantity));
        Assert.Equal(line.Line.RemainingRefund, line.Refund);
        Assert.Equal("1 thùng 5 lon", line.RemainingText);
        Assert.Equal("19 lon", line.ReturnedText);
    }

    [Fact]
    public void Whole_cases_left_are_picked_as_cases_and_the_rest_in_cans()
    {
        var sheet = new ReturnSheet(Sale(returnedCans: 24));
        sheet.ToggleLine(11);
        Assert.Equal((false, 1m), (sheet.LineOf(11).InBaseUnit, sheet.LineOf(11).Quantity));

        var partly = new ReturnSheet(Sale(returnedCans: 5));
        partly.ReturnAll();
        Assert.Equal((true, 43m), (partly.LineOf(11).InBaseUnit, partly.LineOf(11).Quantity));
        Assert.True(partly.ReturnsEverythingLeft);
    }

    [Fact]
    public void Can_refund_preview_uses_the_same_share_as_the_domain()
    {
        var sheet = new ReturnSheet(Sale());
        sheet.ToggleUnit(11);

        sheet.SetQuantity(11, 7);

        Assert.Equal(99_167m, sheet.LineOf(11).Refund); // 680.000 × 7 / 48
        sheet.SetQuantity(11, 0);
        Assert.Equal(0m, sheet.RefundTotal);
        sheet.SetQuantity(11, -3);
        Assert.False(sheet.LineOf(11).IsSelected);
    }

    [Fact]
    public void The_request_says_which_lines_are_in_cans()
    {
        var sheet = new ReturnSheet(Sale());
        sheet.ToggleUnit(11);
        sheet.SetQuantity(11, 5);
        sheet.SetQuantity(12, 1);
        sheet.SetReason("Móp");

        var request = sheet.BuildRequest().Value;

        Assert.Equal(
            new[] { new ReturnLineInput(11, 5, true, true), new ReturnLineInput(12, 1, true, false) },
            request.Lines);
    }

    [Fact]
    public void Cans_picked_are_kept_on_reload_and_cut_to_what_another_counter_left()
    {
        var old = new ReturnSheet(Sale());
        old.ToggleUnit(11);
        old.SetQuantity(11, 30);
        var fresh = new ReturnSheet(Sale(returnedCans: 24));

        var reduced = fresh.CopySelectionFrom(old);

        Assert.Equal(1, reduced);
        Assert.Equal((true, 24m), (fresh.LineOf(11).InBaseUnit, fresh.LineOf(11).Quantity));

        var cases = new ReturnSheet(Sale());
        cases.SetQuantity(11, 2);
        var after = new ReturnSheet(Sale(returnedCans: 5));
        Assert.Equal(1, after.CopySelectionFrom(cases));
        Assert.Equal((true, 43m), (after.LineOf(11).InBaseUnit, after.LineOf(11).Quantity));
    }

    [Fact]
    public void Without_a_known_base_unit_the_line_keeps_the_old_fraction_of_a_case()
    {
        var sheet = new ReturnSheet(Sale(baseUnit: null));

        sheet.SetQuantity(11, 0.5m);

        var line = sheet.LineOf(11);
        Assert.False(line.Line.CanReturnInBaseUnit);
        Assert.Equal((false, 0.5m, "thùng"), (line.InBaseUnit, line.Quantity, line.ReturnUnit));
        Assert.Equal(12m, line.BaseQuantity);
        Assert.Equal("0", line.ReturnedText);
    }
}
