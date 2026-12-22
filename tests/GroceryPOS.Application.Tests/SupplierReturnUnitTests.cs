using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Inventory;
using GroceryPOS.Application.Purchasing;
using GroceryPOS.Application.Tests.Fakes;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Partners;

namespace GroceryPOS.Application.Tests;

/// <summary>Returning goods to the supplier by the thùng / lốc: the sheet and the service.</summary>
public class SupplierReturnUnitTests
{
    private readonly InMemoryGoodsReceiptRepository _receipts = new();
    private readonly InMemorySupplierRepository _suppliers = new();
    private readonly InMemorySupplierReturnRepository _returns = new();
    private readonly InMemoryProductRepository _products = new();
    private readonly InMemoryStockMovementRepository _movements = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly UserSessionStore _session = new();
    private readonly RecordingAuditService _audit = new();
    private readonly FakeClock _clock = new();
    private readonly Supplier _supplier = new("NCC01", "Tổng đại lý bia");
    private readonly Product _beer;

    public SupplierReturnUnitTests()
    {
        _suppliers.Add(_supplier);
        _beer = new Product("BIA01", "Bia Tiger lon", 1, "lon", costPrice: 10_000, sellPrice: 15_000, VatRate.Ten);
        _beer.SetBarcode("BEERCAN1");
        _beer.SetUnits([new("lốc", 6, 88_000, "PACK6"), new("thùng", 24, 340_000, "CASE24")]);
        _products.Add(_beer);
        _session.SignIn(new UserSession(5, "thukho", "Lê Văn C", SystemRoles.Storekeeper, new HashSet<string> { Permissions.PurchasesManage }, _clock.Now));
    }

    private const string CanBarcode = "BEERCAN1";
    private const string CaseBarcode = "CASE24";

    private SupplierReturnService Returns() =>
        new(_returns, _receipts, _suppliers, _products, _movements, _uow, _session, _audit, _clock);

    private IReadOnlyList<StockItem> Catalog() => _products.All
        .Select(p => new StockItem(
            p.Id, p.Code, p.Barcode, p.Name, p.CategoryId, "Đồ uống", p.Unit, p.StockQuantity, p.MinStockLevel, p.CostPrice, p.SellPrice, p.IsActive,
            new StockPackList(p.Units.Select(u => new StockPack(u.Name, u.Factor, u.Barcode)))))
        .ToList();

    /// <summary>3 thùng at 252.000 ₫ (= 72 lon at 10.500 ₫).</summary>
    private async Task<ReturnableReceiptDto> ReceiveCasesAsync(decimal cases = 3)
    {
        var service = new GoodsReceiptService(_receipts, _suppliers, _products, _movements, _uow, _session, _audit, _clock);
        var draft = await service.SaveDraftAsync(new SaveGoodsReceiptRequest(
            null, _supplier.Id, [new GoodsReceiptLineInput(_beer.Id, cases, 252_000, Unit: "thùng", UnitFactor: 24)]));
        Assert.True((await service.CompleteAsync(draft.Value.Id)).IsSuccess);
        return (await Returns().GetReturnableAsync(draft.Value.Code)).Value;
    }

    [Fact]
    public async Task Goods_received_by_the_case_are_offered_back_by_the_case_at_the_case_cost()
    {
        var receipt = await ReceiveCasesAsync();

        var dto = Assert.Single(receipt.Lines);
        Assert.Equal(("thùng", 24, 252_000m), (dto.ReceivedUnit, dto.ReceivedUnitFactor, dto.ReceivedUnitCost));
        var sheet = SupplierReturnSheet.FromReceipt(receipt, Catalog());
        var line = Assert.Single(sheet.Lines);

        Assert.Equal("thùng (24 lon)", line.UnitDisplay);
        Assert.Equal(3m, line.MaxQuantity);
        Assert.Equal(72m, line.BaseMaxQuantity);
        Assert.Equal(252_000m, line.DefaultUnitPrice);
        Assert.Equal(252_000m, line.MaxUnitPrice);

        var scan = sheet.Scan("2*" + CaseBarcode);
        Assert.Equal(SupplierReturnScanOutcome.Added, scan.Outcome);
        Assert.Contains("trả 2 thùng (= 48 lon) × 252.000", scan.Message);
        Assert.Equal(504_000m, sheet.Total);
        Assert.Equal(48m, sheet.TotalQuantity);
        Assert.Equal(504_000m, sheet.CostValue);
    }

    [Fact]
    public async Task A_case_return_posts_cans_out_of_stock_and_counts_as_cans_returned()
    {
        var receipt = await ReceiveCasesAsync();
        var sheet = SupplierReturnSheet.FromReceipt(receipt, Catalog());
        sheet.Scan(CaseBarcode);
        sheet.SetReason("Hàng móp");

        var request = sheet.BuildRequest().Value;
        var input = Assert.Single(request.Lines);
        Assert.Equal(("thùng", 24, 1m, (decimal?)null), (input.Unit, input.UnitFactor, input.Quantity, input.UnitPrice));

        var posted = await Returns().CreateAsync(request);

        Assert.True(posted.IsSuccess, posted.IsFailure ? posted.Error.Message : null);
        Assert.Equal(48m, _beer.StockQuantity);
        var slip = Assert.Single(posted.Value.Return.Lines);
        Assert.Equal(("thùng", 24, "lon", 24m), (slip.Unit, slip.UnitFactor, slip.BaseUnit, slip.BaseQuantity));
        Assert.Equal("thùng (24 lon)", slip.UnitDisplay);
        Assert.Equal(-24m, _movements.All.Last().Quantity);

        // The next return against the receipt sees 24 cans gone, not 1.
        var again = (await Returns().GetReturnableAsync(receipt.Code)).Value;
        Assert.Equal(24m, Assert.Single(again.Lines).ReturnedQuantity);
        Assert.Equal(2m, Assert.Single(SupplierReturnSheet.FromReceipt(again, Catalog()).Lines).MaxQuantity);
    }

    [Fact]
    public async Task Changing_unit_keeps_the_goods_where_whole_packs_allow()
    {
        var sheet = SupplierReturnSheet.FromReceipt(await ReceiveCasesAsync(), Catalog());
        var line = sheet.Lines[0];

        Assert.True(sheet.ChangeUnit(line.ProductId, null).IsSuccess);   // back to cans
        sheet.SetQuantity(line.ProductId, 30);
        Assert.Equal(10_500m, line.UnitPrice);

        var next = sheet.NextUnit(line.ProductId);                        // lon → lốc: 30 lon = 5 lốc
        Assert.Equal(("lốc", 5m, 30m, 63_000m), (next.Value.Unit, line.Quantity, line.BaseQuantity, line.UnitPrice));

        sheet.NextUnit(line.ProductId);                                   // lốc → thùng: only 1 whole case
        Assert.Equal(("thùng", 1m, 252_000m), (line.Unit, line.Quantity, line.UnitPrice));

        sheet.NextUnit(line.ProductId);                                   // thùng → lon
        Assert.Equal(("lon", 24m), (line.Unit, line.Quantity));
        Assert.True(sheet.ChangeUnit(line.ProductId, "két").IsFailure);
    }

    [Fact]
    public async Task A_typed_price_keeps_its_price_per_can_when_the_unit_changes()
    {
        var sheet = SupplierReturnSheet.FromReceipt(await ReceiveCasesAsync(), Catalog());
        var line = sheet.Lines[0];
        sheet.SetQuantity(line.ProductId, 1);
        Assert.True(sheet.SetUnitPrice(line.ProductId, 240_000).IsSuccess); // agreed 10.000 ₫ a can
        Assert.True(sheet.SetUnitPrice(line.ProductId, 252_001).IsFailure);

        sheet.ChangeUnit(line.ProductId, "lốc");

        Assert.Equal((4m, 60_000m), (line.Quantity, line.UnitPrice));
        Assert.True(line.PriceChanged);
    }

    [Fact]
    public async Task A_can_scanned_onto_a_case_line_is_refused()
    {
        var sheet = SupplierReturnSheet.FromReceipt(await ReceiveCasesAsync(), Catalog());
        sheet.Scan(CaseBarcode);

        var scan = sheet.Scan(CanBarcode);

        Assert.Equal(SupplierReturnScanOutcome.UnitMismatch, scan.Outcome);
        Assert.Contains("đang trả theo thùng", scan.Message);
        Assert.Equal(1m, sheet.Lines[0].Quantity);

        // With nothing picked yet, scanning the can switches the line to cans.
        sheet.Remove(sheet.Lines[0].ProductId);
        Assert.Equal(SupplierReturnScanOutcome.Added, sheet.Scan(CanBarcode).Outcome);
        Assert.Equal(("lon", 1m, 10_500m), (sheet.Lines[0].Unit, sheet.Lines[0].Quantity, sheet.Lines[0].UnitPrice));
    }

    [Fact]
    public async Task Fewer_cans_left_than_a_case_are_offered_in_cans()
    {
        var receipt = await ReceiveCasesAsync(cases: 1);
        _beer.AdjustStock(-10);                                           // 14 cans left on the shelf
        receipt = (await Returns().GetReturnableAsync(receipt.Code)).Value;
        var sheet = SupplierReturnSheet.FromReceipt(receipt, Catalog());
        var line = sheet.Lines[0];

        Assert.Equal("lon", line.Unit);
        sheet.ChangeUnit(line.ProductId, "thùng");
        Assert.Equal(0m, line.MaxQuantity);
        Assert.Equal("Chưa đủ 1 thùng", line.LimitText);
        var scan = sheet.Add(line.ProductId);
        Assert.Equal(SupplierReturnScanOutcome.AtMaximum, scan.Outcome);
        Assert.Contains("chưa đủ 1 thùng", scan.Message);
    }

    [Fact]
    public void A_free_return_scans_a_case_at_the_cost_of_a_case()
    {
        _beer.AdjustStock(48);
        var sheet = SupplierReturnSheet.ForSupplier(_supplier.Id, _supplier.Name, 1_000_000, Catalog());

        var scan = sheet.Scan(CaseBarcode);

        Assert.Equal(SupplierReturnScanOutcome.Added, scan.Outcome);
        var line = scan.Line!;
        Assert.Equal(("thùng", 240_000m, 2m), (line.Unit, line.UnitPrice, line.MaxQuantity));
        Assert.Null(line.MaxUnitPrice);
    }

    [Fact]
    public async Task A_pack_resized_meanwhile_blocks_the_sheet_and_is_refused_by_the_service()
    {
        var receipt = await ReceiveCasesAsync();
        var sheet = SupplierReturnSheet.FromReceipt(receipt, Catalog());
        sheet.Scan(CaseBarcode);
        sheet.SetReason("Hàng móp");
        var request = sheet.BuildRequest().Value;

        _beer.SetUnits([new("lốc", 6, 88_000, "PACK6"), new("thùng", 20, 300_000, "CASE24")]);

        var refused = await Returns().CreateAsync(request);
        Assert.True(refused.IsFailure);
        Assert.Equal("supplier_return.unit", refused.Error.Code);
        Assert.Contains("vừa được đổi thành 20 lon", refused.Error.Message);
        Assert.Equal(72m, _beer.StockQuantity);

        var refresh = sheet.Refresh((await Returns().GetReturnableAsync(receipt.Code)).Value, Catalog());
        var line = sheet.Lines[0];
        Assert.True(line.IsUnitStale);
        Assert.Contains(line, refresh.Updated);
        Assert.Contains("đã đổi từ 24 thành 20 lon", sheet.Blocker);

        Assert.True(sheet.NextUnit(line.ProductId).IsSuccess);            // re-read the new size
        Assert.False(line.IsUnitStale);
        Assert.Equal((20, 1m), (line.UnitFactor, line.Quantity));
        Assert.Null(sheet.Blocker);
    }
}
