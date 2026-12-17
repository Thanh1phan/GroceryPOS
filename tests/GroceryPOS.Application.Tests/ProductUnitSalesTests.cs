using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Catalog;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Reports;
using GroceryPOS.Application.Sales;
using GroceryPOS.Application.Tests.Fakes;
using GroceryPOS.Domain.Auditing;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Application.Tests;

/// <summary>Đơn vị quy đổi end to end: set up, scan, cart, checkout, void, return, park and report.</summary>
public class ProductUnitSalesTests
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
    private readonly PosLookupService _lookup;

    public ProductUnitSalesTests()
    {
        _categories.Add(new Category("Bia"));
        _beer = new Product("BIA01", "Bia Tiger", 1, "lon", costPrice: 12_500, sellPrice: 15_000, VatRate.Ten);
        _beer.SetBarcode("BEER-CAN");
        _beer.SetUnits([new("thùng", 24, 340_000, "BEER-CASE"), new("lốc", 6, 88_000)]);
        _beer.AdjustStock(100);
        _products.Add(_beer);
        _lookup = new PosLookupService(_products, _customers);
        SignIn([.. Permissions.All]);
    }

    private void SignIn(params string[] permissions) =>
        _session.SignIn(new UserSession(7, "thungan", "Trần Thị B", SystemRoles.Cashier, permissions.ToHashSet(), _clock.Now));

    private CheckoutService Checkout(SalesOptions? options = null) =>
        new(_sales, _products, _movements, _customers, new InvoiceNumberGenerator(_sales), _uow, _session, _audit, _clock, options);

    private ProductUnitService Units() => new(_products, _uow, _session, _audit);

    private async Task<PosProductDto> ScanAsync(string code) => (await _lookup.FindForScanAsync(code)).Value;

    private async Task<Sale> SellAsync(PosCart cart)
    {
        var result = await Checkout().CheckoutAsync(cart.BuildRequest().Value);
        Assert.True(result.IsSuccess);
        return _sales.All.Single(s => s.Id == result.Value.SaleId);
    }

    [Fact]
    public async Task Scanning_the_case_barcode_sells_a_case()
    {
        var scanned = await ScanAsync("BEER-CASE");

        Assert.Equal(("thùng", 24, 340_000m, "BEER-CASE"), (scanned.Unit, scanned.UnitFactor, scanned.SellPrice, scanned.Barcode));
        Assert.Equal("lon", scanned.BaseUnitName);
        Assert.Equal("lon", (await ScanAsync("BIA01")).Unit);
        Assert.Equal("thùng", Assert.Single(await _lookup.SearchAsync("BEER-CASE")).Unit);
        Assert.Equal(await ScanAsync("BEER-CASE"), scanned); // value equality despite the unit list
    }

    [Fact]
    public async Task Cart_keeps_units_apart_and_warns_on_their_combined_stock()
    {
        var cart = new PosCart();
        var cans = cart.Add(await ScanAsync("BEER-CAN"), 4);
        var cases = cart.Add(await ScanAsync("BEER-CASE"), 4); // 96 + 4 = 100 in stock
        Assert.Equal(2, cart.Lines.Count);
        Assert.False(cases.ExceedsStock);

        cart.Increment(cans);

        Assert.True(cans.ExceedsStock);
        Assert.True(cases.ExceedsStock);
    }

    [Fact]
    public async Task Changing_the_unit_reprices_merges_and_drops_only_a_dong_discount()
    {
        var cart = new PosCart();
        var line = cart.Add(await ScanAsync("BEER-CAN"), 2);
        cart.SetLineDiscount(line, DiscountInput.Percent(10));
        Assert.Same(line, cart.ChangeUnit(line, "lốc"));
        Assert.Equal((176_000m, 17_600m), (line.GrossAmount, line.DiscountAmount));

        cart.SetLineDiscount(line, DiscountInput.Amount(5_000));
        var cases = cart.Add(await ScanAsync("BEER-CASE"));
        Assert.Same(cases, cart.ChangeUnit(line, "thùng"));
        Assert.Equal(3m, Assert.Single(cart.Lines).Quantity);
        Assert.Equal(0m, cases.DiscountAmount);
    }

    [Fact]
    public async Task Checkout_takes_base_units_and_void_puts_them_back()
    {
        var cart = new PosCart();
        cart.Add(await ScanAsync("BEER-CASE"), 2);
        cart.Add(await ScanAsync("BEER-CAN"), 3);

        var sale = await SellAsync(cart);

        Assert.Equal(725_000m, sale.Total);
        Assert.Equal(49m, _beer.StockQuantity);
        Assert.Equal(-51m, Assert.Single(_movements.All).Quantity);

        Assert.True((await Checkout().VoidAsync(sale.Id, "Nhầm")).IsSuccess);
        Assert.Equal(100m, _beer.StockQuantity);
    }

    [Fact]
    public async Task Checkout_checks_stock_in_base_units_and_refuses_a_removed_unit()
    {
        var strict = SalesOptions.Default with { AllowNegativeStock = false };
        CheckoutRequest Cases(decimal quantity) => new(
            [new CheckoutLine(_beer.Id, quantity, Unit: "thùng")], [new PaymentInput(PaymentMethod.Cash, 340_000 * quantity)]);

        Assert.Equal("product.stock", (await Checkout(strict).CheckoutAsync(Cases(5))).Error.Code);

        _beer.SetUnits([]);
        var removed = await Checkout().CheckoutAsync(Cases(1));
        Assert.Equal("sale.unit", removed.Error.Code);
        Assert.Equal(100m, _beer.StockQuantity);
    }

    [Fact]
    public async Task Returns_restock_base_units_at_base_cost_and_reports_count_base_units()
    {
        var cart = new PosCart();
        cart.Add(await ScanAsync("BEER-CASE"), 2);
        var sale = await SellAsync(cart);
        var returns = new ReturnService(_sales, _returns, _products, _movements, _customers, _uow, _session, _audit, _clock);

        var result = await returns.CreateAsync(new CreateReturnRequest(sale.Id, [new ReturnLineInput(sale.Lines[0].Id, 1)], "Lon móp"));

        Assert.Equal(340_000m, result.Value.RefundTotal);
        Assert.Equal(76m, _beer.StockQuantity);
        var movement = _movements.All[^1];
        Assert.Equal((24m, 12_500m), (movement.Quantity, movement.UnitCost));

        var day = StoreCalendar.DateOf(_clock.Now, TimeSpan.FromHours(7));
        var reports = new ReportService(_sales, _returns, _products, _categories, _session, _clock);
        var row = Assert.Single((await reports.GetBestSellersAsync(new BestSellerQuery(new ReportPeriod(day, day)))).Value.Rows);
        Assert.Equal((24m, "lon", 340_000m), (row.Quantity, row.Unit, row.Revenue));
    }

    [Fact]
    public async Task Parked_orders_come_back_in_their_unit_or_say_why_not()
    {
        var service = new ParkedOrderService(new InMemoryParkedOrderStore(), _products, _customers, _session, _clock);
        var cart = new PosCart();
        cart.Add(await ScanAsync("BEER-CASE"));
        var parked = (await service.ParkAsync(cart)).Value;
        _beer.SetUnits([new("thùng", 24, 345_000, "BEER-CASE"), new("lốc", 6, 88_000)]);

        var resumed = (await service.ResumeAsync(parked.Id, cart)).Value;
        Assert.Equal((24, 345_000m), (cart.Lines[0].Product.UnitFactor, cart.Lines[0].UnitPrice));
        Assert.Contains("(thùng)", Assert.Single(resumed.Notices));

        cart.Add(await ScanAsync("BEER-CAN"));
        parked = (await service.ParkAsync(cart)).Value;
        _beer.SetUnits([new("thùng", 20, 290_000)]); // a case now holds another number: do not sell it silently
        resumed = (await service.ResumeAsync(parked.Id, cart)).Value;
        Assert.Equal("lon", Assert.Single(cart.Lines).Unit);
        Assert.Contains("thùng 24", Assert.Single(resumed.Notices));
    }

    [Fact]
    public async Task Saving_units_audits_the_change_and_each_new_price()
    {
        var result = await Units().SaveAsync(_beer.Id, [new("thùng", 24, 350_000, "BEER-CASE")]);

        Assert.True(result.IsSuccess);
        Assert.Equal(350_000m, Assert.Single(_beer.Units).SellPrice);
        Assert.Equal([AuditActions.ProductUnitsChanged, AuditActions.PriceChanged], _audit.Actions);

        Assert.True((await Units().SaveAsync(_beer.Id, [new("thùng", 24, 350_000, "BEER-CASE")])).IsSuccess);
        Assert.Equal(1, _uow.SaveCount); // unchanged: not saved again
    }

    [Fact]
    public async Task Unit_barcodes_are_unique_across_products_in_both_directions()
    {
        var water = new Product("NUOC01", "Nước suối", 1, "chai", 3_000, 5_000);
        water.SetBarcode("WATER");
        _products.Add(water);

        Assert.Equal("conflict", (await Units().SaveAsync(_beer.Id, [new("thùng", 24, 340_000, "WATER")])).Error.Code);

        var products = new ProductService(_products, _categories, new InMemoryPriceHistoryRepository(), _uow, _session, _audit, _clock);
        SaveProductRequest Request(Product p, string barcode) => new(p.Code, barcode, p.Name, 1, p.Unit, p.CostPrice, p.SellPrice, p.VatRate, 0);
        Assert.Equal("conflict", (await products.UpdateAsync(water.Id, Request(water, "BEER-CASE"))).Error.Code);
        Assert.Equal("conflict", (await products.UpdateAsync(_beer.Id, Request(_beer, "BEER-CASE"))).Error.Code);
    }

    [Fact]
    public async Task Prices_and_factors_need_the_price_permission_but_a_barcode_does_not()
    {
        SignIn(Permissions.ProductsManage);

        Assert.True((await Units().SaveAsync(_beer.Id, [new("lốc", 6, 88_000, "BEER-PACK"), new("thùng", 24, 340_000)])).IsSuccess);
        Assert.Equal("BEER-PACK", _beer.FindUnit("lốc")!.Barcode);
        Assert.Equal(ProductErrors.PriceChangeNotAllowed, (await Units().SaveAsync(_beer.Id, [new("lốc", 6, 90_000)])).Error);
        Assert.Equal(ProductErrors.PriceChangeNotAllowed, (await Units().SaveAsync(_beer.Id, [new("lốc", 8, 88_000)])).Error);

        SignIn(Permissions.ProductsView);
        Assert.True((await Units().GetAsync(_beer.Id)).IsSuccess);
        Assert.True((await Units().SaveAsync(_beer.Id, [])).IsFailure);
    }
}
