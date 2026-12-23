using GroceryPOS.Application.Common;
using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Inventory;
using GroceryPOS.Application.Purchasing;
using GroceryPOS.Application.Tests.Fakes;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Partners;
using GroceryPOS.Domain.Purchasing;

namespace GroceryPOS.Application.Tests;

/// <summary>The supplier's last price per product and unit, pre-filled on the goods receipt editor.</summary>
public class SupplierPriceDraftTests
{
    private const int Supplier = 3;
    private const int OtherSupplier = 4;

    private static readonly StockPackList BeerPacks = new([new("lốc", 6, "PACK6"), new("thùng", 24, "CASE24")]);

    private static StockItem Beer(StockPackList? packs = null) =>
        new(1, "BIA01", "CAN", "Bia Tiger", 1, "Đồ uống", "lon", 48, 0, 10_000, 15_000, true, packs ?? BeerPacks);

    private static StockItem Water() => new(2, "NUOC01", "WATER", "Nước suối", 1, "Đồ uống", "chai", 0, 0, 4_000, 6_000, true);

    private static SupplierPrice Price(int productId, string unit, int factor, decimal cost, string code = "PN261210-0003") =>
        new(productId, unit, factor, cost, code, new DateTimeOffset(2026, 12, 10, 3, 0, 0, TimeSpan.Zero));

    private static readonly SupplierPrice[] BeerPrices = [Price(1, "thùng", 24, 235_000), Price(1, "lon", 1, 9_900)];

    private static GoodsReceiptDraft NewDraft(StockItem? beer = null)
    {
        var draft = new GoodsReceiptDraft([beer ?? Beer(), Water()], canChangePrices: true);
        draft.SetSupplier(Supplier);
        return draft;
    }

    [Fact]
    public void New_lines_start_at_the_suppliers_last_price_for_that_unit()
    {
        var draft = NewDraft();
        draft.SetSupplierPrices(Supplier, BeerPrices);

        var cases = draft.Scan("2*CASE24").Line!;
        var water = draft.Add(2).Value;

        Assert.Equal(235_000m, cases.UnitCost);                       // not 24 × 9.900
        Assert.Equal(GoodsReceiptPriceSource.LastPurchase, cases.PriceSource);
        Assert.Equal("PN261210-0003", cases.LastPurchase!.ReceiptCode);
        Assert.Equal(235_000m, cases.LastPurchaseCost);
        Assert.Equal(4_000m, water.UnitCost);                        // no price from this supplier → current cost
        Assert.Equal(GoodsReceiptPriceSource.CurrentCost, water.PriceSource);
        Assert.Null(water.LastPurchase);
    }

    [Fact]
    public void Prices_arriving_later_fill_untyped_lines_and_leave_typed_ones()
    {
        var draft = NewDraft();
        draft.Add(1, 24);                       // 10.000 (cost)
        draft.Add(2, 10);
        draft.UpdateLine(2, 10, 4_500);         // typed

        var changed = draft.SetSupplierPrices(Supplier, [.. BeerPrices, Price(2, "chai", 1, 3_800)]);

        Assert.Equal(1, changed);
        Assert.Equal(9_900m, draft.Find(1)!.UnitCost);
        Assert.Equal(4_500m, draft.Find(2)!.UnitCost);
        Assert.Equal(3_800m, draft.Find(2)!.LastPurchaseCost);
        Assert.Equal(18.4m, draft.Find(2)!.LastPurchaseChangePercent);   // 4.500 vs 3.800
        Assert.True(draft.IsDirty);
    }

    [Fact]
    public void Changing_supplier_drops_the_old_prices_and_late_answers_for_it_are_ignored()
    {
        var draft = NewDraft();
        draft.SetSupplierPrices(Supplier, BeerPrices);
        draft.Add(1, 24);
        Assert.Equal(9_900m, draft.Find(1)!.UnitCost);

        draft.SetSupplier(OtherSupplier);
        Assert.Equal(10_000m, draft.Find(1)!.UnitCost);              // back to the cost until the new prices come
        Assert.Null(draft.Find(1)!.LastPurchase);
        Assert.Empty(draft.SupplierPrices);

        Assert.Equal(0, draft.SetSupplierPrices(Supplier, BeerPrices));   // answer for the supplier left behind
        Assert.Equal(10_000m, draft.Find(1)!.UnitCost);

        draft.SetSupplierPrices(OtherSupplier, [Price(1, "lon", 1, 10_200)]);
        Assert.Equal(10_200m, draft.Find(1)!.UnitCost);
    }

    [Fact]
    public void Ctrl_U_takes_the_price_of_the_new_unit_unless_the_price_was_typed()
    {
        var draft = NewDraft();
        draft.SetSupplierPrices(Supplier, BeerPrices);
        draft.Add(1, 2);

        Assert.Equal(235_000m, draft.ChangeUnit(1, "thùng").Value.UnitCost);
        Assert.Equal(GoodsReceiptPriceSource.LastPurchase, draft.Find(1)!.PriceSource);

        // No lốc price from this supplier: from a supplier price, the price per can is kept.
        var pack = draft.ChangeUnit(1, "lốc").Value;
        Assert.Equal(58_750m, pack.UnitCost);                         // 235.000 / 24 × 6
        Assert.Equal(GoodsReceiptPriceSource.Converted, pack.PriceSource);
        Assert.Null(pack.LastPurchase);

        draft.ChangeUnit(1, null);
        Assert.Equal(9_900m, draft.Find(1)!.UnitCost);                 // the can has its own price again

        draft.UpdateLine(1, 2, 9_500);
        var typed = draft.ChangeUnit(1, "thùng").Value;
        Assert.Equal(228_000m, typed.UnitCost);                       // typed 9.500 / lon × 24
        Assert.Equal(GoodsReceiptPriceSource.Typed, typed.PriceSource);
        Assert.Equal(-3m, typed.LastPurchaseChangePercent);            // vs 235.000 last time
    }

    [Fact]
    public void Without_supplier_prices_Ctrl_U_still_uses_the_cost_of_the_pack()
    {
        var draft = NewDraft();
        draft.Add(1, 1);

        Assert.Equal(240_000m, draft.ChangeUnit(1, "thùng").Value.UnitCost);
        Assert.Equal(GoodsReceiptPriceSource.CurrentCost, draft.Find(1)!.PriceSource);
    }

    [Fact]
    public void A_price_paid_for_a_case_of_another_size_is_not_offered()
    {
        var draft = NewDraft();
        draft.SetSupplierPrices(Supplier, [Price(1, "thùng", 20, 200_000)]);

        var line = draft.Scan("CASE24").Line!;

        Assert.Equal(240_000m, line.UnitCost);
        Assert.Null(line.LastPurchase);
    }

    [Fact]
    public void Reorder_suggestions_use_the_suppliers_price_of_the_base_unit()
    {
        var draft = NewDraft();
        draft.SetSupplierPrices(Supplier, BeerPrices);

        draft.AddSuggestions([new ReorderSuggestion(1, "BIA01", "Bia Tiger", "lon", 0, 24, 48, 10_000), new ReorderSuggestion(2, "NUOC01", "Nước", "chai", 0, 6, 12, 4_000)]);

        Assert.Equal(9_900m, draft.Find(1)!.UnitCost);
        Assert.Equal(GoodsReceiptPriceSource.LastPurchase, draft.Find(1)!.PriceSource);
        Assert.Equal(4_000m, draft.Find(2)!.UnitCost);
    }

    [Fact]
    public void Prices_of_a_saved_draft_are_never_replaced()
    {
        var saved = new GoodsReceiptDto(
            9, "PN261220-0001", GoodsReceiptStatus.Draft, "Phiếu tạm", DateTimeOffset.UnixEpoch, Supplier, "NCC", null, null,
            0, 0, 0, 0, 0, null, null,
            [new GoodsReceiptLineDto(1, "BIA01", "Bia Tiger", "thùng", 1, 250_000, 0, 0, 250_000, 250_000, null, 24, "lon")]);
        var draft = GoodsReceiptDraft.FromDto([Beer(), Water()], true, saved);

        Assert.Equal(0, draft.SetSupplierPrices(Supplier, BeerPrices));

        var line = draft.Find(1)!;
        Assert.Equal(250_000m, line.UnitCost);
        Assert.Equal(GoodsReceiptPriceSource.Typed, line.PriceSource);
        Assert.Equal(235_000m, line.LastPurchaseCost);                // still shown for comparison
        Assert.False(draft.IsDirty);
    }
}

public class SupplierPriceServiceTests
{
    private readonly InMemoryGoodsReceiptRepository _receipts = new();
    private readonly InMemorySupplierRepository _suppliers = new();
    private readonly InMemoryProductRepository _products = new();
    private readonly InMemoryStockMovementRepository _movements = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly UserSessionStore _session = new();
    private readonly RecordingAuditService _audit = new();
    private readonly FakeClock _clock = new();
    private readonly Supplier _brewery = new("NCC01", "Công ty bia");
    private readonly Supplier _other = new("NCC02", "Đại lý khác");
    private readonly Product _beer;
    private readonly Product _water;

    public SupplierPriceServiceTests()
    {
        _suppliers.Add(_brewery);
        _suppliers.Add(_other);
        _beer = new Product("BIA01", "Bia Tiger lon", 1, "lon", costPrice: 10_000, sellPrice: 15_000, VatRate.Ten);
        _beer.SetUnits([new("thùng", 24, 340_000, "CASE24")]);
        _products.Add(_beer);
        _water = new Product("NUOC01", "Nước suối", 1, "chai", costPrice: 4_000, sellPrice: 6_000);
        _products.Add(_water);
        SignIn(Permissions.PurchasesManage);
    }

    private void SignIn(params string[] permissions) =>
        _session.SignIn(new UserSession(5, "thukho", "Lê Văn C", SystemRoles.Storekeeper, permissions.ToHashSet(), _clock.Now));

    private GoodsReceiptService CreateSut() => new(_receipts, _suppliers, _products, _movements, _uow, _session, _audit, _clock);

    private async Task<string> ReceiveAsync(Supplier supplier, bool complete, params GoodsReceiptLineInput[] lines)
    {
        var sut = CreateSut();
        var saved = await sut.SaveDraftAsync(new SaveGoodsReceiptRequest(null, supplier.Id, lines));
        Assert.True(saved.IsSuccess, saved.IsFailure ? saved.Error.Message : null);
        if (complete)
        {
            Assert.True((await sut.CompleteAsync(saved.Value.Id)).IsSuccess);
        }

        _clock.Advance(TimeSpan.FromDays(7));
        return saved.Value.Code;
    }

    [Fact]
    public async Task The_newest_completed_price_per_unit_wins()
    {
        await ReceiveAsync(_brewery, true,
            new GoodsReceiptLineInput(_beer.Id, 2, 230_000, Unit: "thùng", UnitFactor: 24),
            new GoodsReceiptLineInput(_water.Id, 24, 3_900));
        var second = await ReceiveAsync(_brewery, true,
            new GoodsReceiptLineInput(_beer.Id, 1, 236_000, Unit: "thùng", UnitFactor: 24),
            new GoodsReceiptLineInput(_water.Id, 12, 0));          // hàng tặng: says nothing about the price
        var third = await ReceiveAsync(_brewery, true, new GoodsReceiptLineInput(_beer.Id, 12, 9_950));
        await ReceiveAsync(_brewery, false, new GoodsReceiptLineInput(_beer.Id, 1, 999_000, Unit: "thùng", UnitFactor: 24));  // draft
        await ReceiveAsync(_other, true, new GoodsReceiptLineInput(_beer.Id, 1, 200_000, Unit: "thùng", UnitFactor: 24));

        var result = await CreateSut().GetSupplierPricesAsync(_brewery.Id);

        Assert.True(result.IsSuccess);
        var prices = result.Value;
        Assert.Equal(3, prices.Count);
        Assert.Equal((9_950m, third), (prices[0].UnitCost, prices[0].ReceiptCode));            // newest first
        var cases = prices.Single(p => p.IsPack);
        Assert.Equal(("thùng", 24, 236_000m, second), (cases.Unit, cases.UnitFactor, cases.UnitCost, cases.ReceiptCode));
        Assert.Equal(3_900m, prices.Single(p => p.ProductId == _water.Id).UnitCost);
    }

    [Fact]
    public async Task Prices_older_than_a_year_are_forgotten()
    {
        await ReceiveAsync(_brewery, true, new GoodsReceiptLineInput(_beer.Id, 24, 9_000));
        _clock.Advance(TimeSpan.FromDays(GoodsReceiptService.PriceMemoryDays));

        var result = await CreateSut().GetSupplierPricesAsync(_brewery.Id);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value);
    }

    [Fact]
    public async Task Needs_the_purchasing_permission()
    {
        SignIn(Permissions.InventoryView);

        var result = await CreateSut().GetSupplierPricesAsync(_brewery.Id);

        Assert.Equal("forbidden", result.Error.Code);
    }
}
