using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Authentication;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Inventory;
using GroceryPOS.Application.Tests.Fakes;
using GroceryPOS.Domain.Auditing;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Inventory;

namespace GroceryPOS.Application.Tests;

public class InventoryServiceTests
{
    private readonly InMemoryProductRepository _products = new();
    private readonly InMemoryStockMovementRepository _movements = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly UserSessionStore _session = new();
    private readonly RecordingAuditService _audit = new();
    private readonly FakeClock _clock = new(); // 2026-10-08 02:00 UTC = 09:00 in Vietnam
    private readonly Product _beer;
    private readonly Product _eggs;
    private readonly Product _sugar;

    public InventoryServiceTests()
    {
        _beer = new Product("BIA01", "Bia Sài Gòn lon 330ml", 1, "lon", costPrice: 11_000, sellPrice: 14_000, VatRate.Ten);
        _beer.AdjustStock(48);
        _beer.SetMinStockLevel(24);
        _products.Add(_beer);

        _eggs = new Product("TRUNG01", "Trứng gà (vỉ 10)", 1, "vỉ", costPrice: 28_000, sellPrice: 35_000);
        _eggs.SetMinStockLevel(5);
        _products.Add(_eggs); // out of stock

        _sugar = new Product("DUONG01", "Đường Biên Hòa 1kg", 1, "gói", costPrice: 22_000, sellPrice: 27_000);
        _sugar.AdjustStock(3);
        _sugar.SetMinStockLevel(10);
        _products.Add(_sugar);

        SignIn(Permissions.InventoryView, Permissions.InventoryAdjust);
    }

    private InventoryService CreateSut() => new(_products, _movements, _uow, _session, _audit, _clock);

    private void SignIn(params string[] permissions) =>
        _session.SignIn(new UserSession(5, "thukho", "Lê Văn C", SystemRoles.Storekeeper, permissions.ToHashSet(), _clock.Now));

    [Fact]
    public async Task Adjust_writes_ledger_entry_audits_and_saves()
    {
        var result = await CreateSut().AdjustAsync(new StockAdjustmentRequest(_beer.Id, -2, StockAdjustmentReason.Damaged, "Lon bị móp"));

        Assert.True(result.IsSuccess);
        Assert.Equal(46m, _beer.StockQuantity);
        Assert.Equal(46m, result.Value.BalanceAfter);
        Assert.Equal(-22_000m, result.Value.CostValue);
        Assert.False(result.Value.IsLowStock);

        var movement = Assert.Single(_movements.All);
        Assert.Equal(StockMovementType.Adjustment, movement.Type);
        Assert.Equal(StockAdjustmentReason.Damaged, movement.Reason);
        Assert.Equal(5, movement.UserId);

        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(AuditActions.StockAdjusted, entry.Action);
        Assert.Contains("Hư hỏng", entry.Details!);
        Assert.Contains("48 → 46", entry.Details!);
        Assert.Equal(1, _uow.SaveCount);
    }

    [Fact]
    public async Task Adjust_rejects_missing_permission_unknown_product_and_broken_rules()
    {
        SignIn(Permissions.InventoryView);
        var forbidden = await CreateSut().AdjustAsync(new StockAdjustmentRequest(_beer.Id, -1, StockAdjustmentReason.Lost));

        SignIn(Permissions.InventoryAdjust);
        var sut = CreateSut();
        var missing = await sut.AdjustAsync(new StockAdjustmentRequest(999, -1, StockAdjustmentReason.Lost));
        var wrongDirection = await sut.AdjustAsync(new StockAdjustmentRequest(_beer.Id, 5, StockAdjustmentReason.Expired));
        var belowZero = await sut.AdjustAsync(new StockAdjustmentRequest(_sugar.Id, -4, StockAdjustmentReason.Lost));

        Assert.Equal("forbidden", forbidden.Error.Code);
        Assert.Equal("not_found", missing.Error.Code);
        Assert.Equal("stock.reason", wrongDirection.Error.Code);
        Assert.Equal("product.stock", belowZero.Error.Code);
        Assert.Equal(3m, _sugar.StockQuantity);
        Assert.Empty(_movements.All);
        Assert.Equal(0, _uow.SaveCount);
    }

    [Fact]
    public async Task Adjust_requires_sign_in()
    {
        _session.SignOut();

        var result = await CreateSut().AdjustAsync(new StockAdjustmentRequest(_beer.Id, -1, StockAdjustmentReason.Lost));

        Assert.Equal("auth.required", result.Error.Code);
    }

    [Fact]
    public async Task Count_sets_counted_quantities_and_reports_variance()
    {
        var result = await CreateSut().CountAsync(new StockCountRequest(
            new[]
            {
                new StockCountLine(_beer.Id, 45),   // 3 missing
                new StockCountLine(_eggs.Id, 2),    // 2 found
                new StockCountLine(_sugar.Id, 3),   // matches
            },
            "Kiểm kê cuối tháng"));

        Assert.True(result.IsSuccess);
        var count = result.Value;
        Assert.Equal("KK261008-090000", count.Code);
        Assert.Equal(2, count.MismatchCount);
        Assert.Equal(-33_000m, count.ShortageValue);
        Assert.Equal(56_000m, count.SurplusValue);
        Assert.Equal(23_000m, count.NetVarianceValue);

        Assert.Equal(45m, _beer.StockQuantity);
        Assert.Equal(2m, _eggs.StockQuantity);
        Assert.Equal(3m, _sugar.StockQuantity);

        Assert.Equal(2, _movements.All.Count);
        Assert.True(_movements.All.All(m => m.Type == StockMovementType.StockCount && m.ReferenceCode == count.Code));
        Assert.Equal(AuditActions.StockCounted, Assert.Single(_audit.Entries).Action);
        Assert.Equal(1, _uow.SaveCount);
    }

    [Fact]
    public async Task Count_validates_all_lines_before_changing_anything()
    {
        var sut = CreateSut();

        var empty = await sut.CountAsync(new StockCountRequest(Array.Empty<StockCountLine>()));
        var duplicate = await sut.CountAsync(new StockCountRequest(new[] { new StockCountLine(_beer.Id, 40), new StockCountLine(_beer.Id, 41) }));
        var negative = await sut.CountAsync(new StockCountRequest(new[] { new StockCountLine(_beer.Id, 40), new StockCountLine(_sugar.Id, -1) }));
        var missing = await sut.CountAsync(new StockCountRequest(new[] { new StockCountLine(_beer.Id, 40), new StockCountLine(404, 1) }));

        Assert.Equal(InventoryErrors.EmptyCount, empty.Error);
        Assert.Contains("nhiều lần", duplicate.Error.Message);
        Assert.Contains("không được âm", negative.Error.Message);
        Assert.Equal("not_found", missing.Error.Code);
        Assert.Equal(48m, _beer.StockQuantity);
        Assert.Empty(_movements.All);
    }

    [Fact]
    public async Task Ledger_lists_movements_with_opening_and_closing_balance()
    {
        var sut = CreateSut();
        await sut.AdjustAsync(new StockAdjustmentRequest(_beer.Id, -2, StockAdjustmentReason.Damaged));
        _clock.Advance(TimeSpan.FromDays(1));
        var dayTwo = _clock.Now;
        await sut.AdjustAsync(new StockAdjustmentRequest(_beer.Id, 6, StockAdjustmentReason.Found));
        _clock.Advance(TimeSpan.FromHours(2));
        await sut.CountAsync(new StockCountRequest(new[] { new StockCountLine(_beer.Id, 50) }));
        _clock.Advance(TimeSpan.FromDays(1));
        var dayThree = _clock.Now.AddHours(-12);
        await sut.AdjustAsync(new StockAdjustmentRequest(_beer.Id, -1, StockAdjustmentReason.InternalUse));

        var all = (await sut.GetLedgerAsync(_beer.Id)).Value;
        var period = (await sut.GetLedgerAsync(_beer.Id, dayTwo, dayThree)).Value;

        Assert.Equal(4, all.Entries.Count);
        Assert.Equal(48m, all.OpeningBalance);
        Assert.Equal(49m, all.ClosingBalance);
        Assert.Equal("Điều chỉnh", all.Entries[0].TypeName);
        Assert.Equal("Hư hỏng", all.Entries[0].ReasonName);
        Assert.Equal(2m, all.Entries[0].QuantityOut);

        Assert.Equal(2, period.Entries.Count);
        Assert.Equal(46m, period.OpeningBalance);
        Assert.Equal(6m, period.TotalIn);
        Assert.Equal(2m, period.TotalOut);
        Assert.Equal(50m, period.ClosingBalance);
        Assert.Equal(StockMovementType.StockCount, period.Entries[1].Type);
    }

    [Fact]
    public async Task Ledger_of_quiet_period_uses_balance_at_period_end()
    {
        var sut = CreateSut();
        var from = _clock.Now.AddDays(-2);
        var to = _clock.Now.AddDays(-1);
        await sut.AdjustAsync(new StockAdjustmentRequest(_beer.Id, -8, StockAdjustmentReason.Expired));

        var ledger = (await sut.GetLedgerAsync(_beer.Id, from, to)).Value;
        var invalid = await sut.GetLedgerAsync(_beer.Id, to, from);

        Assert.Empty(ledger.Entries);
        Assert.Equal(48m, ledger.OpeningBalance);
        Assert.Equal(48m, ledger.ClosingBalance);
        Assert.Equal(InventoryErrors.InvalidPeriod, invalid.Error);
    }

    [Fact]
    public async Task Low_stock_lists_out_of_stock_first_then_largest_shortage()
    {
        _beer.Deactivate();
        _beer.AdjustStock(-40); // inactive products are never reported

        var result = await CreateSut().GetLowStockAsync();

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { "TRUNG01", "DUONG01" }, result.Value.Select(i => i.ProductCode));
        Assert.True(result.Value[0].IsOutOfStock);
        Assert.Equal(7m, result.Value[1].Shortage);
    }

    [Fact]
    public async Task Read_queries_require_inventory_view()
    {
        SignIn(Permissions.SalesCreate);
        var sut = CreateSut();

        Assert.Equal("forbidden", (await sut.GetLowStockAsync()).Error.Code);
        Assert.Equal("forbidden", (await sut.GetLedgerAsync(_beer.Id)).Error.Code);
        Assert.Equal("forbidden", (await sut.GetStockListAsync()).Error.Code);
    }

    [Fact]
    public async Task Stock_list_is_open_to_purchasing_for_the_goods_receipt_editor()
    {
        SignIn(Permissions.PurchasesManage);
        var sut = CreateSut();

        Assert.True((await sut.GetStockListAsync()).IsSuccess);
        Assert.Equal("forbidden", (await sut.GetLowStockAsync()).Error.Code);
    }
}

public class InventoryExpiryServiceTests
{
    private readonly UserSessionStore _session = new();
    private readonly FakeClock _clock = new(); // 2026-10-08 02:00 UTC = 09:00 in Vietnam

    private InventoryService CreateSut(Sales.SalesOptions? options = null) => new(
        new InMemoryProductRepository(), new InMemoryStockMovementRepository(), new FakeUnitOfWork(), _session, new RecordingAuditService(), _clock, options);

    private void SignIn(params string[] permissions) =>
        _session.SignIn(new UserSession(5, "thukho", "Lê Văn C", SystemRoles.Storekeeper, permissions.ToHashSet(), _clock.Now));

    [Fact]
    public async Task Expiring_list_needs_inventory_view_and_is_empty_without_lot_tracking()
    {
        Assert.Equal(AuthErrors.NotAuthenticated, (await CreateSut().GetExpiringAsync()).Error);

        SignIn(Permissions.SalesCreate);
        Assert.Equal("forbidden", (await CreateSut().GetExpiringAsync()).Error.Code);

        SignIn(Permissions.InventoryView);
        var overview = await CreateSut(new Sales.SalesOptions { ExpiryWarningDays = 10 }).GetExpiringAsync();
        Assert.True(overview.IsSuccess);
        Assert.Equal((new DateOnly(2026, 10, 8), 10), (overview.Value.Today, overview.Value.WarningDays));
        Assert.Empty(overview.Value.Lots);
    }

    [Fact]
    public async Task Write_off_needs_inventory_adjust_and_at_least_one_lot()
    {
        var request = new LotWriteOffRequest([new LotWriteOffLine(1, 2)]);
        SignIn(Permissions.InventoryView);
        var forbidden = await CreateSut().WriteOffLotsAsync(request);
        Assert.Equal(("forbidden", "Bạn không có quyền hủy hàng hết hạn."), (forbidden.Error.Code, forbidden.Error.Message));

        SignIn(Permissions.InventoryAdjust);
        Assert.Equal(InventoryErrors.EmptyWriteOff, (await CreateSut().WriteOffLotsAsync(new LotWriteOffRequest([]))).Error);
    }
}

public class ExpiringLotItemTests
{
    private static ExpiringLotItem Lot(int days, string? number = "A1", decimal quantity = 3) => new(
        1, 1, "SP001", "Sữa tươi", "hộp", true, number, new DateOnly(2027, 1, 15), days, quantity, 7_333, "PN270101-0001", DateTimeOffset.UnixEpoch);

    [Theory]
    [InlineData(-3, "Quá hạn 3 ngày", ExpiringLotItem.ExpiredStatus, true, true)]
    [InlineData(0, "Hôm nay", ExpiringLotItem.ExpiresTodayStatus, false, true)]
    [InlineData(12, "Còn 12 ngày", ExpiringLotItem.ExpiringStatus, false, false)]
    public void Days_status_and_write_off_follow_the_expiry_day(int days, string text, string status, bool expired, bool canWriteOff)
    {
        var lot = Lot(days);
        Assert.Equal((text, status, expired, canWriteOff), (lot.DaysText, lot.StatusName, lot.IsExpired, lot.CanWriteOff));
    }

    [Fact]
    public void Value_is_rounded_to_the_dong_and_the_lot_text_drops_a_missing_number()
    {
        Assert.Equal(21_999m, Lot(1).CostValue); // 3 × 7.333
        Assert.Equal(733m, Lot(1, quantity: 0.1m).CostValue); // 733,3
        Assert.Equal("Lô A1 · HSD 15/01/2027", Lot(1).LotDisplay);
        Assert.Equal("HSD 15/01/2027", Lot(1, number: null).LotDisplay);
        Assert.Equal(new DateTime(2027, 1, 15), Lot(1).ExpiryDateTime);
    }

    [Fact]
    public void Overview_splits_expired_from_expiring_counts_and_values()
    {
        var overview = new ExpiryOverview(new DateOnly(2027, 1, 1), 30, [Lot(-1), Lot(0), Lot(5, quantity: 1)]);
        Assert.Equal((1, 2), (overview.ExpiredCount, overview.ExpiringCount));
        Assert.Equal((21_999m, 21_999m + 7_333m), (overview.ExpiredValue, overview.ExpiringValue));
        Assert.Single(overview.Expired);
        Assert.Equal(0m, new LotWriteOffResult([]).TotalValue);
    }
}

public class FefoPlanTests
{
    private static StockLotDto Lot(int id, string? number, DateOnly? expiry, decimal quantity, int days = 10) =>
        new(id, number, expiry, DateTimeOffset.UnixEpoch.AddDays(id), "PN1", quantity, quantity, expiry is null ? null : days);

    private static ProductLots Product(decimal stock, decimal untracked, params StockLotDto[] lots) =>
        new(1, "SP001", "Sữa", "hộp", stock, untracked, lots);

    [Fact]
    public void Untracked_stock_goes_first_then_the_earliest_expiry_and_dateless_lots_last()
    {
        var lots = Product(12, 2,
            Lot(1, "NODATE", null, 3),
            Lot(2, "LATE", new DateOnly(2027, 3, 1), 4),
            Lot(3, "SOON", new DateOnly(2027, 1, 10), 3, days: -2));

        var plan = FefoPlan.For(lots, 8);

        Assert.Equal([(null, 2m), ("SOON", 3m), ("LATE", 3m)], plan.Select(t => (t.Lot?.LotNumber, t.Quantity)));
        Assert.Equal("2 hộp chưa theo lô, 3 hộp Lô SOON · HSD 10/01/2027 (đã hết hạn), 3 hộp Lô LATE · HSD 01/03/2027", FefoPlan.Describe(plan, "hộp"));
        Assert.Equal(12m, FefoPlan.For(lots, 100).Sum(t => t.Quantity));
    }

    [Fact]
    public void Nothing_to_say_when_no_lot_is_touched_or_nothing_is_taken()
    {
        var lots = Product(12, 5, Lot(1, "A", new DateOnly(2027, 3, 1), 7));
        Assert.Null(FefoPlan.Describe(FefoPlan.For(lots, 5), "hộp")); // all untracked
        Assert.Empty(FefoPlan.For(lots, 0));
        Assert.Empty(FefoPlan.For(lots, -1));
        Assert.Equal(0.5m, FefoPlan.For(lots, 5.5m)[1].Quantity);
    }
}
