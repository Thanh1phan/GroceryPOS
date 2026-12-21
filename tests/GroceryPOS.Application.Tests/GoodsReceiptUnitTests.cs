using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Inventory;
using GroceryPOS.Application.Purchasing;
using GroceryPOS.Application.Tests.Fakes;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Partners;

namespace GroceryPOS.Application.Tests;

/// <summary>Entering goods receipts by the thùng / lốc on the editor draft.</summary>
public class GoodsReceiptDraftUnitTests
{
    private static readonly StockPackList BeerPacks = new([new("thùng", 24, "CASE24"), new("lốc", 6, "PACK6")]);

    private static StockItem Beer(StockPackList? packs = null, decimal stock = 48, decimal cost = 10_000) =>
        new(1, "BIA01", "CAN", "Bia Tiger", 1, "Đồ uống", "lon", stock, 0, cost, 15_000, true, packs ?? BeerPacks);

    private static StockItem Water() => new(2, "NUOC01", "WATER", "Nước suối", 1, "Đồ uống", "chai", 0, 0, 4_000, 6_000, true);

    private static GoodsReceiptDraft NewDraft(StockItem? beer = null)
    {
        var draft = new GoodsReceiptDraft([beer ?? Beer(), Water()], canChangePrices: true);
        draft.SetSupplier(3);
        return draft;
    }

    [Fact]
    public void Scanning_the_case_barcode_receives_cases_at_the_cost_of_a_case()
    {
        var draft = NewDraft();

        var scan = draft.Scan("2*CASE24");

        Assert.Equal(GoodsReceiptScanOutcome.Added, scan.Outcome);
        var line = scan.Line!;
        Assert.Equal("thùng", line.Unit);
        Assert.Equal("thùng (24 lon)", line.UnitDisplay);
        Assert.Equal(2m, line.Quantity);
        Assert.Equal(240_000m, line.UnitCost);              // 24 × giá vốn 10.000
        Assert.Equal(48m, line.BaseQuantity);
        Assert.Equal(96m, line.StockAfter);
        Assert.Contains("SL 2 thùng (= 48 lon) × 240.000", scan.Message);

        Assert.Equal(GoodsReceiptScanOutcome.Increased, draft.Scan("CASE24").Outcome);
        Assert.Equal(3m, line.Quantity);
    }

    [Fact]
    public void A_can_is_not_added_to_a_case_line()
    {
        var draft = NewDraft();
        draft.Scan("CASE24");

        var scan = draft.Scan("CAN");

        Assert.Equal(GoodsReceiptScanOutcome.UnitMismatch, scan.Outcome);
        Assert.Contains("đang nhập theo thùng", scan.Message);
        Assert.Equal(1m, draft.Find(1)!.Quantity);
        Assert.True(draft.Add(1, 1, "lon").IsFailure);
        Assert.True(draft.Add(1, 1, "thùng").IsSuccess);
        Assert.True(draft.Add(1, 1, "két").IsFailure);
    }

    [Fact]
    public void Preview_works_per_can_for_a_case_line()
    {
        var draft = NewDraft();
        draft.Add(1, 2, "thùng");

        Assert.True(draft.UpdateLine(1, 2, 252_000, discountAmount: 0, newSellPrice: 16_000).IsSuccess);
        var line = draft.Find(1)!;

        Assert.Equal(504_000m, line.NetAmount);
        Assert.Equal(252_000m, line.EffectiveUnitCost);
        Assert.Equal(10_500m, line.EffectiveBaseUnitCost);
        Assert.Equal(5.0m, line.CostChangePercent);          // vs. 10.000 ₫ per can, not per case
        Assert.Equal(10_250m, line.NewAverageCost);          // (48 × 10.000 + 48 × 10.500) / 96
        Assert.False(line.IsBelowCost);
        Assert.Equal(35.9m, line.MarginPercent);             // shelf price per can
    }

    [Fact]
    public void Next_unit_cycles_packs_keeping_quantity_and_the_cost_per_can()
    {
        var draft = NewDraft();
        draft.Add(1, 2);
        draft.UpdateLine(1, 2, 9_500, discountAmount: 1_000);

        var pack = draft.NextUnit(1).Value;
        Assert.Equal("lốc", pack.Unit);
        Assert.Equal(2m, pack.Quantity);
        Assert.Equal(57_000m, pack.UnitCost);
        Assert.Equal(1_000m, pack.DiscountAmount);

        Assert.Equal("thùng", draft.NextUnit(1).Value.Unit);
        Assert.Equal(228_000m, draft.Find(1)!.UnitCost);

        var back = draft.NextUnit(1).Value;
        Assert.False(back.IsPack);
        Assert.Equal(9_500m, back.UnitCost);

        draft.Add(2, 6);
        Assert.False(draft.NextUnit(2).Value.IsPack);        // no packs: stays as it is
        Assert.True(draft.NextUnit(99).IsFailure);
    }

    [Fact]
    public void Changing_to_a_smaller_unit_drops_a_discount_larger_than_the_new_amount()
    {
        var draft = NewDraft();
        draft.Add(1, 1, "thùng");
        draft.UpdateLine(1, 1, 240_000, discountAmount: 20_000);

        var line = draft.ChangeUnit(1, null).Value;

        Assert.Equal(10_000m, line.UnitCost);
        Assert.Equal(0m, line.DiscountAmount);
    }

    [Fact]
    public void BuildRequest_sends_the_unit_and_its_factor()
    {
        var draft = NewDraft();
        draft.Add(1, 2, "thùng");
        draft.Add(2, 12);

        var lines = draft.BuildRequest().Value.Lines;

        Assert.Equal(("thùng", (int?)24), (lines[0].Unit, lines[0].UnitFactor));
        Assert.Equal((null, (int?)null), (lines[1].Unit, lines[1].UnitFactor));
    }

    [Fact]
    public void A_saved_case_line_comes_back_as_a_case_line()
    {
        var dto = new GoodsReceiptDto(
            5, "PN1", Domain.Purchasing.GoodsReceiptStatus.Draft, "Phiếu tạm", DateTimeOffset.UnixEpoch, 3, "NCC", null, null,
            480_000, 0, 480_000, 0, 480_000, null, null,
            [new GoodsReceiptLineDto(1, "BIA01", "Bia Tiger", "thùng", 2, 240_000, 0, 0, 480_000, 240_000, null, 24, "lon")]);

        var draft = GoodsReceiptDraft.FromDto([Beer(), Water()], true, dto);

        var line = Assert.Single(draft.Lines);
        Assert.Equal("thùng", line.PackName);
        Assert.Equal(48m, line.BaseQuantity);
        Assert.Null(draft.Blocker);
        Assert.Equal(48m, dto.Lines[0].BaseQuantity);
        Assert.Equal(10_000m, dto.Lines[0].EffectiveBaseUnitCost);
        Assert.Equal("thùng (24 lon)", dto.Lines[0].UnitDisplay);
    }

    [Fact]
    public void A_pack_resized_meanwhile_blocks_the_receipt_until_the_unit_is_picked_again()
    {
        var draft = NewDraft();
        draft.Add(1, 2, "thùng");
        var resized = new StockPackList([new("thùng", 20, "CASE24"), new("lốc", 6, "PACK6")]);

        var refresh = draft.RefreshCatalog([Beer(resized), Water()]);

        Assert.Equal([1], refresh.UnitChanged.Select(l => l.ProductId));
        Assert.True(refresh.NeedsReview);
        var line = draft.Find(1)!;
        Assert.True(line.IsUnitStale);
        Assert.Equal("Đổi quy cách", line.StatusName);
        Assert.Contains("đã đổi từ 24 thành 20 lon", draft.Blocker);

        var fixedLine = draft.NextUnit(1).Value;               // re-picks the same pack at its new size
        Assert.Equal(("thùng", 20), (fixedLine.Unit, fixedLine.UnitFactor));
        Assert.Equal(200_000m, fixedLine.UnitCost);
        Assert.Null(draft.Blocker);

        draft.RefreshCatalog([Beer(StockPackList.Empty), Water()]);
        Assert.Contains("không còn đơn vị \"thùng\"", draft.Blocker);
        Assert.False(draft.NextUnit(1).Value.IsPack);
        Assert.Null(draft.Blocker);
    }
}

public class GoodsReceiptServiceUnitTests
{
    private readonly InMemoryGoodsReceiptRepository _receipts = new();
    private readonly InMemorySupplierRepository _suppliers = new();
    private readonly InMemoryProductRepository _products = new();
    private readonly InMemoryStockMovementRepository _movements = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly UserSessionStore _session = new();
    private readonly RecordingAuditService _audit = new();
    private readonly FakeClock _clock = new();
    private readonly Supplier _supplier = new("NCC01", "Công ty bia");
    private readonly Product _beer;

    public GoodsReceiptServiceUnitTests()
    {
        _suppliers.Add(_supplier);
        _beer = new Product("BIA01", "Bia Tiger lon", 1, "lon", costPrice: 10_000, sellPrice: 15_000, VatRate.Ten);
        _beer.SetUnits([new("thùng", 24, 340_000, "CASE24")]);
        _products.Add(_beer);
        _session.SignIn(new UserSession(5, "thukho", "Lê Văn C", SystemRoles.Storekeeper, new HashSet<string> { Permissions.PurchasesManage }, _clock.Now));
    }

    private GoodsReceiptService CreateSut() => new(_receipts, _suppliers, _products, _movements, _uow, _session, _audit, _clock);

    private SaveGoodsReceiptRequest Cases(int factor = 24) =>
        new(null, _supplier.Id, [new GoodsReceiptLineInput(_beer.Id, 2, 252_000, Unit: "thùng", UnitFactor: factor)]);

    [Fact]
    public async Task Receiving_cases_adds_cans_to_stock_at_the_landed_cost_per_can()
    {
        var sut = CreateSut();
        var saved = await sut.SaveDraftAsync(Cases());
        Assert.True(saved.IsSuccess);
        var line = Assert.Single(saved.Value.Lines);
        Assert.Equal(("thùng", 24, "lon"), (line.Unit, line.UnitFactor, line.BaseUnit));

        var completed = await sut.CompleteAsync(saved.Value.Id);

        Assert.True(completed.IsSuccess);
        Assert.Equal(48m, _beer.StockQuantity);
        Assert.Equal(10_500m, _beer.CostPrice);
        Assert.Equal(48m, Assert.Single(completed.Value.Lines).Quantity);
        Assert.Equal(48m, Assert.Single(_movements.All).Quantity);
        Assert.Equal(504_000m, completed.Value.Total);
    }

    [Fact]
    public async Task Saving_is_refused_when_the_pack_size_the_editor_saw_is_out_of_date()
    {
        var result = await CreateSut().SaveDraftAsync(Cases(factor: 20));

        Assert.True(result.IsFailure);
        Assert.Equal("receipt.unit", result.Error.Code);
        Assert.Contains("vừa được đổi thành 24 lon", result.Error.Message);
        Assert.Empty(_receipts.All);
    }

    [Fact]
    public async Task Saving_an_unknown_unit_is_refused()
    {
        var result = await CreateSut().SaveDraftAsync(
            new SaveGoodsReceiptRequest(null, _supplier.Id, [new GoodsReceiptLineInput(_beer.Id, 1, 1_000, Unit: "két")]));

        Assert.True(result.IsFailure);
        Assert.Contains("không có đơn vị \"két\"", result.Error.Message);
    }
}
