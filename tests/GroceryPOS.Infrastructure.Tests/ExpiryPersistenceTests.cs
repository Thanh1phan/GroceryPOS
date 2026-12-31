using GroceryPOS.Application;
using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Authentication;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Inventory;
using GroceryPOS.Application.Purchasing;
using GroceryPOS.Application.Reports;
using GroceryPOS.Application.Sales;
using GroceryPOS.Application.Settings;
using GroceryPOS.Domain.Auditing;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Inventory;
using GroceryPOS.Domain.Partners;
using GroceryPOS.Domain.Sales;
using GroceryPOS.Infrastructure.Persistence;
using GroceryPOS.Infrastructure.Persistence.Seeding;
using GroceryPOS.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Infrastructure.Tests;

/// <summary>
/// Hạn sử dụng 2/2 through the real container and a real SQLite file: the "Sắp hết hạn" list and its window from
/// Cấu hình, the dashboard's Hạn sử dụng counts, Hủy hàng hết hạn taking exactly the chosen lot (all or nothing),
/// and the FEFO preview agreeing with what a stock-out really takes. Lot stock + untracked = product stock throughout.
/// </summary>
public sealed class ExpiryPersistenceTests : IDisposable
{
    private static readonly DateOnly Day0 = new(2026, 12, 31);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "grocerypos-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new() { Now = new DateTimeOffset(2026, 12, 31, 3, 0, 0, TimeSpan.Zero) }; // 10:00 in Vietnam
    private readonly ServiceProvider _app;

    public ExpiryPersistenceTests()
    {
        Directory.CreateDirectory(_dir);
        _app = new ServiceCollection()
            .AddSingleton<TimeProvider>(_clock)
            .AddApplication(new SalesOptions { RequireOpenShift = false })
            .AddInfrastructure(new DatabaseOptions { ConnectionString = $"Data Source={Path.Combine(_dir, "app.db")}" })
            .AddSingleton<IPasswordHasher>(new BCryptPasswordHasher(workFactor: 4))
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    public void Dispose()
    {
        _app.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    private async Task<T> UseAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        using var scope = _app.CreateScope();
        return await work(scope.ServiceProvider);
    }

    private Task<T> InventoryAsync<T>(Func<IInventoryService, Task<T>> work) =>
        UseAsync(sp => work(sp.GetRequiredService<IInventoryService>()));

    /// <summary>Admin signed in; a supplier, "Sữa tươi" (hộp, 5 untracked) and "Bánh mì" (ổ, none).</summary>
    private async Task<(int SupplierId, int MilkId, int BreadId)> SeedAsync()
    {
        return await UseAsync(async sp =>
        {
            await sp.GetRequiredService<IDatabaseInitializer>().InitializeAsync();
            Assert.True((await sp.GetRequiredService<IAuthService>().LoginAsync("admin", "admin123")).IsSuccess);
            var db = sp.GetRequiredService<GroceryDbContext>();
            var category = await db.Categories.FirstAsync();
            var supplier = new Supplier("NCC01", "Vinamilk");
            var milk = new Product("SUA01", "Sữa tươi", category.Id, "hộp", 7_000, 9_000);
            var bread = new Product("BANH01", "Bánh mì", category.Id, "ổ", 3_000, 5_000);
            db.AddRange(supplier, milk, bread);
            await db.SaveChangesAsync();
            db.Add(StockMovement.Apply(milk, StockMovementType.Opening, 5, _clock.Now, null));
            await db.SaveChangesAsync();
            return (supplier.Id, milk.Id, bread.Id);
        });
    }

    private Task<GoodsReceiptCompletion> ReceiveAsync(int supplierId, int productId, decimal quantity, string? lot, DateOnly? expiry, decimal cost = 7_000) =>
        UseAsync(async sp =>
        {
            var receipts = sp.GetRequiredService<IGoodsReceiptService>();
            var draft = await receipts.SaveDraftAsync(new SaveGoodsReceiptRequest(
                null, supplierId, [new GoodsReceiptLineInput(productId, quantity, cost, LotNumber: lot, ExpiryDate: expiry)], PaidAmount: cost * quantity));
            Assert.True(draft.IsSuccess, draft.IsFailure ? draft.Error.Message : null);
            var completed = await receipts.CompleteAsync(draft.Value.Id);
            Assert.True(completed.IsSuccess, completed.IsFailure ? completed.Error.Message : null);
            return completed.Value;
        });

    private Task<ExpiryOverview> ExpiringAsync() => InventoryAsync(async i => (await i.GetExpiringAsync()).Value);

    private Task<ProductLots> LotsAsync(int productId) => InventoryAsync(async i => (await i.GetLotsAsync(productId)).Value);

    private static void AssertReconciles(ProductLots lots) =>
        Assert.Equal(lots.StockQuantity, lots.LotQuantity + lots.UntrackedQuantity);

    /// <summary>Moves the store clock forward by whole days.</summary>
    private void AfterDays(int days) => _clock.Now = _clock.Now.AddDays(days);

    [Fact]
    public async Task Expiring_list_shows_expired_and_soon_expiring_lots_inside_the_configured_window()
    {
        var (supplierId, milk, bread) = await SeedAsync();
        await ReceiveAsync(supplierId, milk, 10, "OLD", Day0.AddDays(2));
        await ReceiveAsync(supplierId, milk, 10, "EDGE", Day0.AddDays(31)); // day 29 of the window after 2 days
        await ReceiveAsync(supplierId, milk, 10, "OUT", Day0.AddDays(32));  // day 30: outside a 30-day window
        await ReceiveAsync(supplierId, milk, 4, null, null);                // untracked, never listed
        await ReceiveAsync(supplierId, bread, 6, "B1", Day0.AddDays(2), cost: 3_000);
        await ReceiveAsync(supplierId, bread, 6, "NODATE", null, cost: 3_000); // a lot without a date is never listed

        AfterDays(2); // OLD and B1 expire today
        var today = await ExpiringAsync();
        Assert.Equal((Day0.AddDays(2), 30), (today.Today, today.WarningDays));
        Assert.Equal(["B1", "OLD", "EDGE"], today.Lots.Select(l => l.LotNumber)); // by expiry, then product name
        var old = today.Lots.Single(l => l.LotNumber == "OLD");
        Assert.Equal((0, ExpiringLotItem.ExpiresTodayStatus, true, false), (old.DaysToExpiry, old.StatusName, old.CanWriteOff, old.IsExpired));
        Assert.Equal(29, today.Lots.Single(l => l.LotNumber == "EDGE").DaysToExpiry);
        Assert.Equal((0, 3), (today.ExpiredCount, today.ExpiringCount));
        Assert.Equal(10 * 7_000 + 6 * 3_000 + 10 * 7_000, today.ExpiringValue);

        // Tomorrow OLD and B1 are past their date.
        AfterDays(1);
        var tomorrow = await ExpiringAsync();
        Assert.Equal((2, 2), (tomorrow.ExpiredCount, tomorrow.ExpiringCount)); // OUT entered the window
        Assert.Equal(10 * 7_000 + 6 * 3_000, tomorrow.ExpiredValue);
        Assert.Equal(("Quá hạn 1 ngày", ExpiringLotItem.ExpiredStatus), (tomorrow.Lots[0].DaysText, tomorrow.Lots[0].StatusName));

        // Cấu hình → 7 days: only the expired lots are left.
        var state = _app.GetRequiredService<StoreSettingsState>();
        state.Apply(state.Settings with { ExpiryWarningDays = 7 });
        var narrow = await ExpiringAsync();
        Assert.Equal(7, narrow.WarningDays);
        Assert.Equal(["B1", "OLD"], narrow.Lots.Select(l => l.LotNumber!).Order(StringComparer.Ordinal));

        // A sold-out lot leaves the list: sell 5 untracked + 4 untracked + 10 of OLD (FEFO: OLD is first).
        var sale = await UseAsync(sp => sp.GetRequiredService<ICheckoutService>().CheckoutAsync(new CheckoutRequest(
            [new CheckoutLine(milk, 19)], [new PaymentInput(PaymentMethod.Cash, 19 * 9_000)])));
        Assert.True(sale.IsSuccess, sale.IsFailure ? sale.Error.Message : null);
        Assert.Equal(["B1"], (await ExpiringAsync()).Lots.Select(l => l.LotNumber!));
    }

    [Fact]
    public async Task Write_off_takes_exactly_the_expired_lot_and_records_reason_lot_and_audit()
    {
        var (supplierId, milk, _) = await SeedAsync();
        await ReceiveAsync(supplierId, milk, 10, "L1", Day0.AddDays(3));
        await ReceiveAsync(supplierId, milk, 10, "L2", Day0.AddDays(40));
        AfterDays(5);
        var expired = Assert.Single((await ExpiringAsync()).Lots);
        Assert.True(expired.IsExpired);

        // 6 of the 10 are found on the shelf (untracked stock of 5 is left alone, unlike a plain adjustment).
        var result = await InventoryAsync(i => i.WriteOffLotsAsync(new LotWriteOffRequest([new LotWriteOffLine(expired.LotId, 6)], "Bỏ khỏi kệ")));
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var line = Assert.Single(result.Value.Lines);
        Assert.Equal((6m, 19m, -42_000m, 4m), (line.Quantity, line.BalanceAfter, line.CostValue, line.LotQuantityLeft));
        Assert.Equal(42_000m, result.Value.TotalValue);

        var lots = await LotsAsync(milk);
        Assert.Equal((19m, 5m), (lots.StockQuantity, lots.UntrackedQuantity));
        Assert.Equal([("L1", 4m), ("L2", 10m)], lots.Lots.Select(l => (l.LotNumber!, l.Quantity)));
        AssertReconciles(lots);

        // The rest of L1 later: the lot closes and leaves the list.
        Assert.True((await InventoryAsync(i => i.WriteOffLotsAsync(new LotWriteOffRequest([new LotWriteOffLine(expired.LotId, 4)])))).IsSuccess);
        Assert.Empty((await ExpiringAsync()).Lots);
        AssertReconciles(await LotsAsync(milk));

        await UseAsync(async sp =>
        {
            var db = sp.GetRequiredService<GroceryDbContext>();
            var movements = await db.StockMovements.Include(m => m.Lots)
                .Where(m => m.ProductId == milk && m.Type == StockMovementType.Adjustment).OrderBy(m => m.Id).ToListAsync();
            Assert.Equal([-6m, -4m], movements.Select(m => m.Quantity));
            Assert.All(movements, m => Assert.Equal(StockAdjustmentReason.Expired, m.Reason));
            Assert.Equal("Lô L1 · HSD 03/01/2027 – Bỏ khỏi kệ", movements[0].Note);
            Assert.Equal("Lô L1 · HSD 03/01/2027", movements[1].Note);
            Assert.All(movements, m => Assert.Equal(m.Quantity, Assert.Single(m.Lots).Quantity)); // all from L1

            var audit = await db.AuditLogs.Where(a => a.Action == AuditActions.StockAdjusted).OrderBy(a => a.Id).ToListAsync();
            Assert.Equal(2, audit.Count);
            Assert.Contains("Hết hạn sử dụng, Lô L1 · HSD 03/01/2027", audit[0].Details!, StringComparison.Ordinal);
            Assert.Contains("tồn 25 → 19", audit[0].Details!, StringComparison.Ordinal);
            return 0;
        });
    }

    [Fact]
    public async Task Write_off_refuses_unexpired_lots_bad_quantities_and_stale_lists_and_saves_nothing()
    {
        var (supplierId, milk, bread) = await SeedAsync();
        await ReceiveAsync(supplierId, milk, 10, "M1", Day0.AddDays(1));
        await ReceiveAsync(supplierId, bread, 6, "B1", Day0.AddDays(5), cost: 3_000);
        await ReceiveAsync(supplierId, bread, 6, "B2", Day0.AddDays(3), cost: 3_000);
        AfterDays(3); // M1 expired, B2 expires today, B1 still good
        var lots = (await ExpiringAsync()).Lots.ToDictionary(l => l.LotNumber!);

        async Task<Error> RefusedAsync(params LotWriteOffLine[] lines)
        {
            var result = await InventoryAsync(i => i.WriteOffLotsAsync(new LotWriteOffRequest(lines)));
            Assert.True(result.IsFailure);
            return result.Error;
        }

        Assert.Contains("còn hạn đến 05/01/2027", (await RefusedAsync(new LotWriteOffLine(lots["M1"].LotId, 10), new LotWriteOffLine(lots["B1"].LotId, 1))).Message, StringComparison.Ordinal);
        Assert.Contains("phải lớn hơn 0", (await RefusedAsync(new LotWriteOffLine(lots["M1"].LotId, 0))).Message, StringComparison.Ordinal);
        Assert.Contains("nhiều lần", (await RefusedAsync(new LotWriteOffLine(lots["M1"].LotId, 1), new LotWriteOffLine(lots["M1"].LotId, 1))).Message, StringComparison.Ordinal);
        Assert.Equal("not_found", (await RefusedAsync(new LotWriteOffLine(9_999, 1))).Code);
        Assert.Equal("validation", (await RefusedAsync()).Code);

        // A list read before a sale asks for more than the lot holds now: conflict, nothing written off.
        var sale = await UseAsync(sp => sp.GetRequiredService<ICheckoutService>().CheckoutAsync(new CheckoutRequest(
            [new CheckoutLine(bread, 2)], [new PaymentInput(PaymentMethod.Cash, 10_000)])));
        Assert.True(sale.IsSuccess, sale.IsFailure ? sale.Error.Message : null); // FEFO: 2 from B2 (expires today)
        var stale = await RefusedAsync(new LotWriteOffLine(lots["M1"].LotId, 10), new LotWriteOffLine(lots["B2"].LotId, 6));
        Assert.Equal("conflict", stale.Code);
        Assert.Contains("chỉ còn 4", stale.Message, StringComparison.Ordinal);

        Assert.Equal(15m, (await LotsAsync(milk)).StockQuantity);
        Assert.Equal(10m, (await LotsAsync(bread)).StockQuantity);
        await UseAsync(async sp =>
        {
            Assert.False(await sp.GetRequiredService<GroceryDbContext>().StockMovements.AnyAsync(m => m.Type == StockMovementType.Adjustment));
            return 0;
        });

        // The fresh list goes through: expired M1 and B2 (expires today) in one write-off.
        var fresh = (await ExpiringAsync()).Lots.Where(l => l.CanWriteOff).Select(l => new LotWriteOffLine(l.LotId, l.Quantity)).ToList();
        var done = await InventoryAsync(i => i.WriteOffLotsAsync(new LotWriteOffRequest(fresh)));
        Assert.True(done.IsSuccess, done.IsFailure ? done.Error.Message : null);
        Assert.Equal(10 * 7_000 + 4 * 3_000, done.Value.TotalValue);
        var milkLots = await LotsAsync(milk);
        var breadLots = await LotsAsync(bread);
        Assert.Equal((5m, 6m), (milkLots.StockQuantity, breadLots.StockQuantity));
        Assert.Equal([("B1", 6m)], breadLots.Lots.Select(l => (l.LotNumber!, l.Quantity)));
        AssertReconciles(milkLots);
        AssertReconciles(breadLots);
    }

    [Fact]
    public async Task Dashboard_counts_expired_and_expiring_lots_with_their_value()
    {
        var (supplierId, milk, bread) = await SeedAsync();
        Task<ExpiryAlert?> AlertAsync() => UseAsync(async sp => (await sp.GetRequiredService<IReportService>().GetDashboardAsync()).Value.Expiry);

        Assert.Equal(ExpiryAlert.None(30), await AlertAsync());

        await ReceiveAsync(supplierId, milk, 10, "M1", Day0.AddDays(1));
        await ReceiveAsync(supplierId, bread, 6, "B1", Day0.AddDays(10), cost: 3_000);
        await ReceiveAsync(supplierId, bread, 6, "B2", Day0.AddDays(60), cost: 3_000);
        AfterDays(2);

        Assert.Equal(new ExpiryAlert(30, 1, 70_000, 1, 18_000, Day0.AddDays(10)), await AlertAsync());
    }

    [Fact]
    public async Task Fefo_preview_matches_what_a_stock_out_takes()
    {
        var (supplierId, milk, _) = await SeedAsync();
        await ReceiveAsync(supplierId, milk, 4, "LATE", Day0.AddDays(90));
        await ReceiveAsync(supplierId, milk, 4, "SOON", Day0.AddDays(20));
        await ReceiveAsync(supplierId, milk, 3, "NODATE", null);

        var before = await LotsAsync(milk);
        var plan = FefoPlan.For(before, 11);
        Assert.Equal([(null, 5m), ("SOON", 4m), ("LATE", 2m)], plan.Select(t => (t.Lot?.LotNumber, t.Quantity)));
        Assert.Equal("5 hộp chưa theo lô, 4 hộp Lô SOON · HSD 20/01/2027, 2 hộp Lô LATE · HSD 31/03/2027", FefoPlan.Describe(plan, "hộp"));

        Assert.True((await InventoryAsync(i => i.AdjustAsync(new StockAdjustmentRequest(milk, -11, StockAdjustmentReason.Damaged)))).IsSuccess);
        var after = await LotsAsync(milk);
        Assert.Equal([("LATE", 2m), ("NODATE", 3m)], after.Lots.Select(l => (l.LotNumber!, l.Quantity)));
        Assert.Equal(0m, after.UntrackedQuantity);
        AssertReconciles(after);

        // More than the product holds: the plan stops at what is there.
        Assert.Equal(5m, FefoPlan.For(after, 50).Sum(t => t.Quantity));
    }
}
