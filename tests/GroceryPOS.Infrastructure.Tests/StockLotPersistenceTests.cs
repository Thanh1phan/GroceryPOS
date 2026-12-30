using GroceryPOS.Application;
using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Authentication;
using GroceryPOS.Application.Inventory;
using GroceryPOS.Application.Purchasing;
using GroceryPOS.Application.Sales;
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
/// Lots and hạn sử dụng through the real container and a real SQLite file: receipts open lots, sales take untracked
/// stock first then FEFO, returns and voids put goods back into the lots they left, a supplier return of a receipt
/// takes that receipt's lot, a count shortage is taken FEFO – and lot stock + untracked always equals product stock.
/// </summary>
public sealed class StockLotPersistenceTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 12, 30);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "grocerypos-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new() { Now = new DateTimeOffset(2026, 12, 30, 3, 0, 0, TimeSpan.Zero) };
    private readonly ServiceProvider _app;

    public StockLotPersistenceTests()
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

    /// <summary>Admin signed in; a supplier and "Sữa tươi" (hộp) with 5 hộp of opening stock (no lot).</summary>
    private async Task<(int SupplierId, int MilkId)> SeedAsync()
    {
        return await UseAsync(async sp =>
        {
            await sp.GetRequiredService<IDatabaseInitializer>().InitializeAsync();
            Assert.True((await sp.GetRequiredService<IAuthService>().LoginAsync("admin", "admin123")).IsSuccess);
            var db = sp.GetRequiredService<GroceryDbContext>();
            var category = await db.Categories.FirstAsync();
            var supplier = new Supplier("NCC01", "Vinamilk");
            var milk = new Product("SUA01", "Sữa tươi", category.Id, "hộp", 7_000, 9_000);
            db.AddRange(supplier, milk);
            await db.SaveChangesAsync();
            db.Add(StockMovement.Apply(milk, StockMovementType.Opening, 5, _clock.Now, null));
            await db.SaveChangesAsync();
            return (supplier.Id, milk.Id);
        });
    }

    private Task<GoodsReceiptCompletion> ReceiveAsync(int supplierId, int productId, decimal quantity, string? lot, DateOnly? expiry) =>
        UseAsync(async sp =>
        {
            var receipts = sp.GetRequiredService<IGoodsReceiptService>();
            var draft = await receipts.SaveDraftAsync(new SaveGoodsReceiptRequest(
                null, supplierId, [new GoodsReceiptLineInput(productId, quantity, 7_000, LotNumber: lot, ExpiryDate: expiry)], PaidAmount: 7_000 * quantity));
            Assert.True(draft.IsSuccess, draft.IsFailure ? draft.Error.Message : null);
            var completed = await receipts.CompleteAsync(draft.Value.Id);
            Assert.True(completed.IsSuccess, completed.IsFailure ? completed.Error.Message : null);
            return completed.Value;
        });

    private Task<CheckoutReceipt> SellAsync(int productId, decimal quantity) =>
        UseAsync(async sp =>
        {
            var sale = await sp.GetRequiredService<ICheckoutService>().CheckoutAsync(new CheckoutRequest(
                [new CheckoutLine(productId, quantity)], [new PaymentInput(PaymentMethod.Cash, 9_000 * quantity)]));
            Assert.True(sale.IsSuccess, sale.IsFailure ? sale.Error.Message : null);
            return sale.Value;
        });

    private Task<ProductLots> LotsAsync(int productId) =>
        UseAsync(async sp => (await sp.GetRequiredService<IInventoryService>().GetLotsAsync(productId)).Value);

    private static void AssertLots(ProductLots lots, decimal untracked, params (string Lot, decimal Quantity)[] expected)
    {
        Assert.Equal(untracked, lots.UntrackedQuantity);
        Assert.Equal(expected, lots.Lots.Select(l => (l.LotNumber!, l.Quantity)));
        Assert.Equal(lots.StockQuantity, lots.LotQuantity + lots.UntrackedQuantity); // reconciles
    }

    [Fact]
    public async Task Lots_follow_receipts_sales_returns_voids_supplier_returns_and_counts()
    {
        var (supplierId, milk) = await SeedAsync();
        var first = await ReceiveAsync(supplierId, milk, 10, "l1", Today.AddDays(60));
        await ReceiveAsync(supplierId, milk, 10, "L2", Today.AddDays(20));
        AssertLots(await LotsAsync(milk), 5, ("L2", 10), ("L1", 10)); // FEFO order, lot numbers upper-cased

        // Sale of 8: the 5 untracked (oldest) first, then 3 from L2 (earliest expiry).
        var sale = await SellAsync(milk, 8);
        AssertLots(await LotsAsync(milk), 0, ("L2", 7), ("L1", 10));

        // Customer brings back 4: the 3 that came from L2 go back to L2, the 4th is untracked.
        var saleLineId = await UseAsync(async sp => (await sp.GetRequiredService<GroceryDbContext>().Sales.SingleAsync(s => s.Id == sale.SaleId)).Lines.Single().Id);
        var returned = await UseAsync(sp => sp.GetRequiredService<IReturnService>().CreateAsync(
            new CreateReturnRequest(sale.SaleId, [new ReturnLineInput(saleLineId, 4)], "Khách đổi ý")));
        Assert.True(returned.IsSuccess, returned.IsFailure ? returned.Error.Message : null);
        AssertLots(await LotsAsync(milk), 1, ("L2", 10), ("L1", 10));

        // A second return of the same invoice can no longer put anything into L2 (it got its 3 back).
        var again = await UseAsync(sp => sp.GetRequiredService<IReturnService>().CreateAsync(
            new CreateReturnRequest(sale.SaleId, [new ReturnLineInput(saleLineId, 1)], "Thêm 1 hộp")));
        Assert.True(again.IsSuccess, again.IsFailure ? again.Error.Message : null);
        AssertLots(await LotsAsync(milk), 2, ("L2", 10), ("L1", 10));

        // Sale of 4 then voided: untracked 2 + L2 2 taken, all of it put back.
        var voided = await SellAsync(milk, 4);
        AssertLots(await LotsAsync(milk), 0, ("L2", 8), ("L1", 10));
        Assert.True((await UseAsync(sp => sp.GetRequiredService<ICheckoutService>().VoidAsync(voided.SaleId, "Bấm nhầm"))).IsSuccess);
        AssertLots(await LotsAsync(milk), 2, ("L2", 10), ("L1", 10));

        // 3 hộp of the first receipt go back to the supplier: they leave L1, the receipt's own lot.
        var receiptId = await UseAsync(async sp => (await sp.GetRequiredService<GroceryDbContext>().GoodsReceipts.SingleAsync(r => r.Code == first.Code)).Id);
        var toSupplier = await UseAsync(sp => sp.GetRequiredService<ISupplierReturnService>().CreateAsync(
            new CreateSupplierReturnRequest(supplierId, [new SupplierReturnLineInput(milk, 3)], "Móp hộp", receiptId, RefundAmount: 21_000, RefundMethod: PaymentMethod.Cash)));
        Assert.True(toSupplier.IsSuccess, toSupplier.IsFailure ? toSupplier.Error.Message : null);
        AssertLots(await LotsAsync(milk), 2, ("L2", 10), ("L1", 7));

        // Count finds 15 of 19: untracked 2 first, then 2 from L2.
        var counted = await UseAsync(sp => sp.GetRequiredService<IInventoryService>().CountAsync(new StockCountRequest([new StockCountLine(milk, 15)])));
        Assert.True(counted.IsSuccess, counted.IsFailure ? counted.Error.Message : null);
        AssertLots(await LotsAsync(milk), 0, ("L2", 8), ("L1", 7));

        // A write-off of 9: all of L2 (8) then 1 of L1. A surplus adjustment is untracked.
        Assert.True((await UseAsync(sp => sp.GetRequiredService<IInventoryService>().AdjustAsync(
            new StockAdjustmentRequest(milk, -9, StockAdjustmentReason.Expired)))).IsSuccess);
        AssertLots(await LotsAsync(milk), 0, ("L1", 6));
        Assert.True((await UseAsync(sp => sp.GetRequiredService<IInventoryService>().AdjustAsync(
            new StockAdjustmentRequest(milk, 2, StockAdjustmentReason.Found)))).IsSuccess);
        AssertLots(await LotsAsync(milk), 2, ("L1", 6));

        // Every lot change is on the ledger: Σ allocations per lot = what the lot holds.
        await UseAsync(async sp =>
        {
            var db = sp.GetRequiredService<GroceryDbContext>();
            var lots = await db.StockLots.ToListAsync();
            var allocations = await db.Set<StockMovementLot>().ToListAsync();
            foreach (var lot in lots)
            {
                Assert.Equal(lot.Quantity, allocations.Where(a => a.StockLotId == lot.Id).Sum(a => a.Quantity));
            }

            Assert.Equal((10m, Today.AddDays(60), first.Code), (lots.Single(l => l.LotNumber == "L1").ReceivedQuantity, lots.Single(l => l.LotNumber == "L1").ExpiryDate, lots.Single(l => l.LotNumber == "L1").ReferenceCode));
            return 0;
        });
    }

    [Fact]
    public async Task Expired_goods_are_not_received_and_the_lot_is_kept_on_the_draft()
    {
        var (supplierId, milk) = await SeedAsync();
        var refused = await UseAsync(sp => sp.GetRequiredService<IGoodsReceiptService>().SaveDraftAsync(new SaveGoodsReceiptRequest(
            null, supplierId, [new GoodsReceiptLineInput(milk, 5, 7_000, ExpiryDate: Today.AddDays(-1))])));
        Assert.True(refused.IsFailure);
        Assert.Contains("hết hạn", refused.Error.Message, StringComparison.Ordinal);

        // Expiring today is still fine; the draft keeps the lot and expiry date.
        var saved = await UseAsync(sp => sp.GetRequiredService<IGoodsReceiptService>().SaveDraftAsync(new SaveGoodsReceiptRequest(
            null, supplierId, [new GoodsReceiptLineInput(milk, 5, 7_000, LotNumber: " ab-12 ", ExpiryDate: Today)])));
        Assert.True(saved.IsSuccess, saved.IsFailure ? saved.Error.Message : null);
        var reread = await UseAsync(sp => sp.GetRequiredService<IGoodsReceiptService>().GetAsync(saved.Value.Id));
        Assert.Equal(("AB-12", (DateOnly?)Today), (reread.Value.Lines.Single().LotNumber, reread.Value.Lines.Single().ExpiryDate));

        // The draft waits until tomorrow: completing it now would receive expired goods.
        _clock.Now = _clock.Now.AddDays(1);
        var late = await UseAsync(sp => sp.GetRequiredService<IGoodsReceiptService>().CompleteAsync(saved.Value.Id));
        Assert.True(late.IsFailure);
        Assert.Contains("hết hạn", late.Error.Message, StringComparison.Ordinal);
        AssertLots(await LotsAsync(milk), 5);
    }

    [Fact]
    public async Task Goods_sold_into_negative_stock_come_out_of_the_next_lot()
    {
        var (supplierId, milk) = await SeedAsync();
        await SellAsync(milk, 8); // stock 5 → −3 (sales may oversell)
        await ReceiveAsync(supplierId, milk, 10, "L1", Today.AddDays(30));

        // 3 of the delivery were already sold: the lot holds 7, the stock is 7.
        AssertLots(await LotsAsync(milk), 0, ("L1", 7));
    }
}
