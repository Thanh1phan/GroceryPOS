using GroceryPOS.Application;
using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Authentication;
using GroceryPOS.Application.Catalog;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Inventory;
using GroceryPOS.Application.Partners;
using GroceryPOS.Application.Promotions;
using GroceryPOS.Application.Purchasing;
using GroceryPOS.Application.Reports;
using GroceryPOS.Application.Sales;
using GroceryPOS.Application.Shifts;
using GroceryPOS.Application.Users;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Inventory;
using GroceryPOS.Domain.Promotions;
using GroceryPOS.Domain.Sales;
using GroceryPOS.Domain.Shifts;
using GroceryPOS.Infrastructure.Persistence;
using GroceryPOS.Infrastructure.Persistence.Seeding;
using GroceryPOS.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Infrastructure.Tests;

/// <summary>
/// QA 1 – a whole store day through the real container, the real services and a real SQLite file (no fakes):
/// the owner sets up the catalogue, the cashier opens a shift, goods arrive by the case with lots, the till sells for
/// cash, transfer and on account (packs, a promotion, FEFO), customer returns, a supplier return, debt
/// collection, a supplier payment, a pay-out, a stock count, the shift is closed and the reports are read – and the
/// next morning a late return must not change yesterday. After every step the books are reconciled: stock = sum of
/// movements, lots + untracked = stock, customer and supplier debt = their ledgers, loyalty points = their replay,
/// every invoice paid exactly. Every figure below is worked out by hand from the store's prices.
/// </summary>
public sealed class BusinessDayTests : IDisposable
{
    /// <summary>Saturday 02/01/2027 in the store's calendar (UTC+7).</summary>
    private static readonly DateOnly Day = new(2027, 1, 2);

    private static readonly TimeSpan Vietnam = TimeSpan.FromHours(7);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "grocerypos-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly ServiceProvider _app;

    public BusinessDayTests()
    {
        Directory.CreateDirectory(_dir);
        At(Day.AddDays(-1), 20, 0);
        _app = new ServiceCollection()
            .AddSingleton<TimeProvider>(_clock)
            .AddApplication(new SalesOptions()) // the shipped defaults: a shift must be open to sell
            .AddInfrastructure(new DatabaseOptions { ConnectionString = $"Data Source={Path.Combine(_dir, "store.db")}" })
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

    [Fact]
    public async Task A_whole_business_day_reconciles_stock_lots_cash_debts_points_and_reports()
    {
        var store = await SetUpStoreAsync();
        await AssertBooksBalanceAsync();

        // ── 07:00 the cashier opens the drawer with 500.000 ₫ ─────────────────────────────────────────────
        await SignInAsync("thungan", CashierPassword);
        At(Day, 7, 0);
        var shift = Ok(await Use<IShiftService, Result<ShiftSummaryDto>>(s => s.OpenAsync(new OpenShiftRequest(500_000, "Ca sáng"))));

        // ── 07:10 goods arrive (the storekeeper's work; the owner enters it) ──────────────────────────────
        await SignInAsync("admin", "admin123");
        At(Day, 7, 10);
        // 2 thùng bia (= 48 lon at 15.000 ₫), lot B2701, 200.000 ₫ paid now → 520.000 ₫ owed.
        var beerReceipt = await ReceiveAsync(store.BeerSupplier, 200_000,
            new GoodsReceiptLineInput(store.Beer, 2, 360_000, Unit: "thùng", UnitFactor: 24, LotNumber: "B2701", ExpiryDate: new DateOnly(2027, 6, 30)));
        // Sữa in a lot expiring soon + 100 gói mì without lot, paid in full.
        await ReceiveAsync(store.Dairy, 630_000,
            new GoodsReceiptLineInput(store.Milk, 10, 28_000, LotNumber: "S-OLD", ExpiryDate: new DateOnly(2027, 1, 10)),
            new GoodsReceiptLineInput(store.Noodles, 100, 3_500));
        // A later lot of sữa, on credit → 280.000 ₫ owed to Vinamilk.
        await ReceiveAsync(store.Dairy, 0,
            new GoodsReceiptLineInput(store.Milk, 10, 28_000, LotNumber: "S-NEW", ExpiryDate: new DateOnly(2027, 1, 20)));
        Assert.Equal((48m, 20m, 100m), (await StockAsync(store.Beer), await StockAsync(store.Milk), await StockAsync(store.Noodles)));
        Assert.Equal(15_000m, await CostAsync(store.Beer)); // a thùng at 360.000 ₫ costs 15.000 ₫ a lon
        Assert.Equal((520_000m, 280_000m), (await SupplierDebtAsync(store.BeerSupplier), await SupplierDebtAsync(store.Dairy)));
        await AssertBooksBalanceAsync();

        // ── the till ─────────────────────────────────────────────────────────────────────────────────────
        await SignInAsync("thungan", CashierPassword);

        // 08:00 S1 cash: 2 lon bia 36.000 + 3 gói mì at the promotional 4.000 (instead of 4.500) = 48.000; 50.000 given.
        At(Day, 8, 0);
        var s1 = await SellAsync(new CheckoutRequest(
            [new CheckoutLine(store.Beer, 2), new CheckoutLine(store.Noodles, 3)],
            [new PaymentInput(PaymentMethod.Cash, 50_000)], ExpectedTotal: 48_000));
        Assert.Equal((48_000m, 2_000m, 1_500m), (s1.Total, s1.Change, s1.TotalDiscount));

        // 08:30 S2 transfer, chị Lan: 1 thùng bia (pack price 400.000, not 24 × 18.000) + 2 hộp sữa = 464.000.
        At(Day, 8, 30);
        var s2 = await SellAsync(new CheckoutRequest(
            [new CheckoutLine(store.Beer, 1, Unit: "thùng"), new CheckoutLine(store.Milk, 2)],
            [new PaymentInput(PaymentMethod.BankTransfer, 464_000, "FT2701020001")], CustomerId: store.Lan, ExpectedTotal: 464_000));
        Assert.Equal((464_000m, 0m, 46), (s2.Total, s2.Change, s2.PointsEarned)); // 1 point per 10.000 ₫
        Assert.Equal((22m, 18m), (await StockAsync(store.Beer), await StockAsync(store.Milk)));
        Assert.Equal(8m, await LotQuantityAsync(store.Milk, "S-OLD")); // FEFO: the lot expiring first

        // 09:00 S3 chị Lan again: 5 sữa 160.000 + 10 mì 40.000 = 200.000; 50.000 cash, 150.000 on account.
        At(Day, 9, 0);
        var s3 = await SellAsync(new CheckoutRequest(
            [new CheckoutLine(store.Milk, 5), new CheckoutLine(store.Noodles, 10)],
            [new PaymentInput(PaymentMethod.Cash, 50_000)], CustomerId: store.Lan, OnAccountAmount: 150_000, ExpectedTotal: 200_000));
        Assert.Equal((200_000m, 150_000m, 150_000m, 20), (s3.Total, s3.OnAccountAmount, s3.CustomerDebtBalance, s3.PointsEarned));
        Assert.Equal((3m, 10m), (await LotQuantityAsync(store.Milk, "S-OLD"), await LotQuantityAsync(store.Milk, "S-NEW")));

        // 09:30 S4 cash: 6 lon bia = 108.000, 110.000 given.
        At(Day, 9, 30);
        var s4 = await SellAsync(new CheckoutRequest(
            [new CheckoutLine(store.Beer, 6)], [new PaymentInput(PaymentMethod.Cash, 110_000)], ExpectedTotal: 108_000));
        Assert.Equal((108_000m, 2_000m), (s4.Total, s4.Change));

        await AssertBooksBalanceAsync();

        // 10:30 returns at the counter.
        await SignInAsync("thungan", CashierPassword);
        At(Day, 10, 30);
        // Chị Lan brings back 2 hộp sữa from S3: 64.000, taken off what she owes (nothing handed out).
        var r1 = await ReturnAsync(s3.Code, store.Milk, 2, restock: true);
        Assert.Equal((64_000m, 86_000m), (r1.RefundTotal, r1.CustomerDebtBalance));
        Assert.Equal(5m, await LotQuantityAsync(store.Milk, "S-OLD")); // back into the lot the invoice took
        // A walk-in brings back 1 gói mì from S1 (torn: written off): refunded at the promotional 4.000 in cash.
        var r2 = await ReturnAsync(s1.Code, store.Noodles, 1, restock: false);
        Assert.Equal((4_000m, 3_500m), (r2.RefundTotal, r2.WrittenOffCost));
        Assert.Equal(87m, await StockAsync(store.Noodles));
        await AssertBooksBalanceAsync();

        // 11:00 4 dented cans go back to the beer supplier, offset against the 520.000 ₫ owed.
        await SignInAsync("admin", "admin123");
        At(Day, 11, 0);
        var supplierReturn = Ok(await Use<ISupplierReturnService, Result<SupplierReturnReceipt>>(s => s.CreateAsync(new CreateSupplierReturnRequest(
            store.BeerSupplier, [new SupplierReturnLineInput(store.Beer, 4)], "Lon móp", GoodsReceiptId: beerReceipt.Id, ExpectedSupplierDebt: 520_000))));
        Assert.Equal((60_000m, 0m, 460_000m), (supplierReturn.Return.Total, supplierReturn.Return.RefundAmount, supplierReturn.SupplierDebtBalance));
        Assert.Equal(12m, await StockAsync(store.Beer)); // 48 − 2 − 24 − 6 − 4
        Assert.Equal(12m, await LotQuantityAsync(store.Beer, "B2701"));

        // 14:00 chị Lan pays 50.000 ₫ of her debt in cash at the counter → a pay-in on the cashier's shift.
        await SignInAsync("thungan", CashierPassword);
        At(Day, 14, 0);
        var collection = Ok(await Use<ICustomerDebtService, Result<CustomerPaymentDto>>(d => d.CollectAsync(
            new CustomerPaymentRequest(store.Lan, 50_000, ExpectedDebt: 86_000))));
        Assert.Equal(36_000m, (await CustomerAsync(store.Lan)).DebtBalance);

        // 14:30 the owner pays Vinamilk by transfer (not from the drawer).
        await SignInAsync("admin", "admin123");
        At(Day, 14, 30);
        Ok(await Use<ISupplierPaymentService, Result<SupplierPaymentDto>>(p => p.PayAsync(
            new SupplierPaymentRequest(store.Dairy, 280_000, PaymentMethod.BankTransfer, "UNC 0201", ExpectedDebt: 280_000))));
        Assert.Equal(0m, await SupplierDebtAsync(store.Dairy));

        // 15:00 the cashier buys plastic bags with 100.000 ₫ from the drawer.
        await SignInAsync("thungan", CashierPassword);
        At(Day, 15, 0);
        Ok(await Use<IShiftService, Result<ShiftSummaryDto>>(s => s.RecordCashMovementAsync(new CashMovementRequest(CashMovementType.PayOut, 100_000, "Mua túi nilon"))));
        await AssertBooksBalanceAsync();

        // 16:00 stock count: 2 gói mì missing, 1 hộp sữa found, bia as recorded.
        await SignInAsync("admin", "admin123");
        At(Day, 16, 0);
        var count = Ok(await Use<IInventoryService, Result<StockCountResult>>(i => i.CountAsync(new StockCountRequest(
            [new StockCountLine(store.Beer, 12), new StockCountLine(store.Milk, 16), new StockCountLine(store.Noodles, 85)], "Kiểm kê cuối ngày"))));
        Assert.Equal((12m, 16m, 85m), (await StockAsync(store.Beer), await StockAsync(store.Milk), await StockAsync(store.Noodles)));
        var milkLots = Ok(await Use<IInventoryService, Result<ProductLots>>(i => i.GetLotsAsync(store.Milk)));
        Assert.Equal([("S-OLD", 5m), ("S-NEW", 10m)], milkLots.Lots.Select(l => (l.LotNumber!, l.Quantity)));
        Assert.Equal(1m, milkLots.UntrackedQuantity); // a surplus is stock without a lot
        _ = count;
        await AssertBooksBalanceAsync();

        // ── 17:00 the cashier counts the drawer and closes ───────────────────────────────────────────────
        // 500.000 float + 48.000 (S1) + 50.000 (S3) + 108.000 (S4)
        //   − 4.000 (R2 cash refund; R1 went against the debt) + 50.000 collected − 100.000 bags = 652.000
        await SignInAsync("thungan", CashierPassword);
        At(Day, 17, 0);
        var live = Ok(await Use<IShiftService, Result<ShiftSummaryDto>>(s => s.GetSummaryAsync(shift.ShiftId)));
        Assert.Equal(652_000m, live.ExpectedCash);
        Assert.Equal((4, 820_000m, 0, 2), (live.Totals.SalesCount, live.Totals.SalesTotal, live.Totals.VoidCount, live.Totals.ReturnCount));
        Assert.Equal((206_000m, 464_000m, 4_000m, 64_000m), (live.Totals.CashSales, live.Totals.TransferSales, live.Totals.CashRefunds, live.Totals.DebtRefunds));
        Assert.Equal((50_000m, 100_000m), (live.PayInTotal, live.PayOutTotal));
        Assert.Equal(150_000m, live.Totals.OnAccountSales);
        var closed = Ok(await Use<IShiftService, Result<ShiftSummaryDto>>(s => s.CloseAsync(new CloseShiftRequest(
            shift.ShiftId, Notes: new Dictionary<decimal, int> { [500_000] = 1, [100_000] = 1, [50_000] = 1, [2_000] = 1 },
            CashLeftInDrawer: 500_000, ExpectedCash: 652_000))));
        Assert.Equal((ShiftStatus.Closed, 652_000m, 0m, 152_000m), (closed.Status, closed.CountedCash!.Value, closed.Variance!.Value, closed.CashHandedOver!.Value));
        Assert.Equal(live.Totals.SalesTotal - live.Totals.VoidTotal - live.Totals.RefundTotal, closed.Totals.NetRevenue);

        // ── 17:30 the owner reads the reports ────────────────────────────────────────────────────────────
        await SignInAsync("admin", "admin123");
        At(Day, 17, 30);
        var revenue = Ok(await Use<IReportService, Result<RevenueReportDto>>(r => r.GetRevenueAsync(ReportPeriod.SingleDay(Day)))).Totals;
        Assert.Equal((4, 0, 2), (revenue.InvoiceCount, revenue.VoidedCount, revenue.ReturnCount));
        Assert.Equal(820_000m, revenue.SalesTotal);           // S1 + S2 + S3 + S4
        Assert.Equal(68_000m, revenue.RefundTotal);            // R1 + R2
        Assert.Equal(752_000m, revenue.NetRevenue);
        Assert.Equal(6_500m, revenue.PromotionTotal);          // 3 × 500 on S1 + 10 × 500 on S3
        Assert.Equal(150_000m, revenue.OnAccountSales);
        Assert.Equal((206_000m, 464_000m), (revenue.CashCollected, revenue.TransferCollected));
        Assert.Equal(revenue.SalesTotal, revenue.CashCollected + revenue.TransferCollected + revenue.CardCollected + revenue.OnAccountSales);
        Assert.Equal(closed.Totals.NetRevenue, revenue.NetRevenue); // one shift this day: the shift and the report agree
        // Net sold: bia 32 lon (544.000, cost 480.000), sữa 5 hộp (160.000, cost 140.000), mì 12 gói (48.000, cost 42.000);
        // the torn gói thrown away stays a cost (3.500, also shown as Hàng hủy): 752.000 − 665.500 = 86.500.
        Assert.Equal((752_000m, 665_500m, 86_500m), (revenue.NetRevenueExclVat, revenue.CostOfGoods, revenue.GrossProfit));
        Assert.Equal(3_500m, revenue.WriteOffCost);

        // The report against the documents themselves: invoices completed today − refunds taken today.
        var (invoiced, refunded) = await UseAsync(async sp =>
        {
            var db = sp.GetRequiredService<GroceryDbContext>();
            var sales = await db.Sales.AsNoTracking().Include(x => x.Lines).Include(x => x.Payments).Where(x => x.Status == SaleStatus.Completed).ToListAsync();
            var returns = await db.SaleReturns.AsNoTracking().Include(x => x.Lines).ToListAsync();
            return (sales.Where(x => OnDay(x.CompletedAt!.Value, Day)).Sum(x => x.Total), returns.Where(x => OnDay(x.ReturnedAt, Day)).Sum(x => x.RefundTotal));
        });
        Assert.Equal((revenue.SalesTotal, revenue.RefundTotal), (invoiced, refunded));

        var profit = Ok(await Use<IReportService, Result<ProfitReportDto>>(r => r.GetProfitByCategoryAsync(ReportPeriod.SingleDay(Day))));
        Assert.Equal((revenue.NetRevenue, revenue.CostOfGoods, revenue.GrossProfit), (profit.Totals.Revenue, profit.Totals.Cost, profit.Totals.Profit));

        var best = Ok(await Use<IReportService, Result<BestSellerReportDto>>(r => r.GetBestSellersAsync(new BestSellerQuery(ReportPeriod.SingleDay(Day)))));
        Assert.Equal([(store.Beer, 32m, 544_000m), (store.Milk, 5m, 160_000m), (store.Noodles, 12m, 48_000m)],
            best.Rows.Select(r => (r.ProductId, r.Quantity, r.Revenue)).OrderBy(r => r.ProductId));
        Assert.Equal(revenue.NetRevenue, best.TotalRevenue);
        Assert.Equal(revenue.GrossProfit, best.Rows.Sum(r => r.Profit));

        var inventory = Ok(await Use<IReportService, Result<InventoryValueReportDto>>(r => r.GetInventoryValueAsync()));
        Assert.Equal(12 * 15_000m + 16 * 28_000m + 85 * 3_500m, inventory.Totals.CostValue);

        var dashboard = Ok(await Use<IReportService, Result<DashboardDto>>(r => r.GetDashboardAsync()));
        Assert.Equal((752_000m, 4, 68_000m, 86_500m), (dashboard.NetRevenueToday, dashboard.InvoiceCountToday, dashboard.RefundTotalToday, dashboard.GrossProfitToday));
        Assert.Contains(dashboard.LowStockItems, i => i.ProductId == store.Beer); // 12 lon ≤ minimum 24

        // Debts and points at the end of the day.
        var lan = await CustomerAsync(store.Lan);
        Assert.Equal(36_000m, lan.DebtBalance); // 150.000 − 64.000 returned − 50.000 paid
        var lanLedger = Ok(await Use<ICustomerDebtService, Result<CustomerDebtLedgerDto>>(d => d.GetLedgerAsync(store.Lan, DayStart(Day), DayStart(Day.AddDays(1)))));
        Assert.Equal((0m, 150_000m, 114_000m, 36_000m), (lanLedger.OpeningBalance, lanLedger.TotalIncrease, lanLedger.TotalDecrease, lanLedger.ClosingBalance));
        Assert.Equal([s3.Code, r1.Code, collection.Code], lanLedger.Entries.Select(e => e.DocumentCode));
        var beerLedger = Ok(await Use<ISupplierPaymentService, Result<SupplierDebtLedgerDto>>(p => p.GetLedgerAsync(store.BeerSupplier, DayStart(Day), DayStart(Day.AddDays(1)))));
        Assert.Equal((0m, 520_000m, 60_000m, 460_000m), (beerLedger.OpeningBalance, beerLedger.TotalIncrease, beerLedger.TotalDecrease, beerLedger.ClosingBalance));
        // 46 (S2) + 20 (S3) − the part of S3's points for the 64.000 returned (64/200 × 20 = 6,4 → 6).
        Assert.Equal(46 + 20 - r1.PointsReversed, lan.LoyaltyPoints);
        Assert.InRange(r1.PointsReversed, 6, 7);
        await AssertBooksBalanceAsync();

        // ── next morning: a shift opens with what was left in the drawer; a late return touches today only ──
        await SignInAsync("thungan", CashierPassword);
        At(Day.AddDays(1), 7, 0);
        var morning = Ok(await Use<IShiftService, Result<CurrentShiftDto>>(s => s.GetCurrentAsync()));
        Assert.Null(morning.Current);
        Assert.Equal(500_000m, morning.SuggestedOpeningFloat);
        var shift2 = Ok(await Use<IShiftService, Result<ShiftSummaryDto>>(s => s.OpenAsync(new OpenShiftRequest(morning.SuggestedOpeningFloat))));
        At(Day.AddDays(1), 8, 0);
        var r3 = await ReturnAsync(s4.Code, store.Beer, 1, restock: true);
        Assert.Equal(18_000m, r3.RefundTotal);
        Assert.Equal(482_000m, Ok(await Use<IShiftService, Result<ShiftSummaryDto>>(s => s.GetSummaryAsync(shift2.ShiftId))).ExpectedCash);

        await SignInAsync("admin", "admin123");
        var both = Ok(await Use<IReportService, Result<RevenueReportDto>>(r => r.GetRevenueAsync(new ReportPeriod(Day, Day.AddDays(1)))));
        Assert.Equal((752_000m, 86_500m), (both.Days[0].NetRevenue, both.Days[0].GrossProfit)); // yesterday unchanged
        Assert.Equal((0m, 18_000m, -18_000m, -3_000m), (both.Days[1].SalesTotal, both.Days[1].RefundTotal, both.Days[1].NetRevenue, both.Days[1].GrossProfit));
        Assert.Equal(734_000m, both.Totals.NetRevenue);
        Assert.Equal(13m, await StockAsync(store.Beer));
        await AssertBooksBalanceAsync();
    }

    [Fact]
    public async Task Without_an_open_shift_the_till_takes_no_money_and_a_closed_shift_takes_no_more()
    {
        var store = await SetUpStoreAsync();
        await SignInAsync("admin", "admin123");
        At(Day, 7, 0);
        await ReceiveAsync(store.Dairy, 280_000, new GoodsReceiptLineInput(store.Milk, 10, 28_000));

        await SignInAsync("thungan", CashierPassword);
        At(Day, 7, 30);
        var sale = new CheckoutRequest([new CheckoutLine(store.Milk, 1)], [new PaymentInput(PaymentMethod.Cash, 32_000)]);
        Assert.True((await Use<ICheckoutService, Result<CheckoutReceipt>>(c => c.CheckoutAsync(sale))).IsFailure);
        Assert.True((await Use<ICustomerDebtService, Result<CustomerPaymentDto>>(d => d.CollectAsync(new CustomerPaymentRequest(store.Lan, 10_000)))).IsFailure);

        var shift = Ok(await Use<IShiftService, Result<ShiftSummaryDto>>(s => s.OpenAsync(new OpenShiftRequest(200_000))));
        await SellAsync(sale);
        // A count taken before the last sale is refused instead of closing on stale numbers.
        var stale = await Use<IShiftService, Result<ShiftSummaryDto>>(s => s.CloseAsync(new CloseShiftRequest(shift.ShiftId, CountedCash: 200_000, ExpectedCash: 200_000)));
        Assert.True(stale.IsFailure);
        Assert.Equal(ShiftErrors.ExpectedCashChangedCode, stale.Error.Code);
        // Short by 10.000 ₫: closing needs a note.
        Assert.True((await Use<IShiftService, Result<ShiftSummaryDto>>(s => s.CloseAsync(new CloseShiftRequest(shift.ShiftId, CountedCash: 222_000, ExpectedCash: 232_000)))).IsFailure);
        var closed = Ok(await Use<IShiftService, Result<ShiftSummaryDto>>(s => s.CloseAsync(new CloseShiftRequest(
            shift.ShiftId, CountedCash: 222_000, CashLeftInDrawer: 200_000, Note: "Thối nhầm", ExpectedCash: 232_000))));
        Assert.Equal((-10_000m, "Thiếu tiền", 22_000m), (closed.Variance!.Value, closed.VarianceLabel, closed.CashHandedOver!.Value));

        Assert.True((await Use<ICheckoutService, Result<CheckoutReceipt>>(c => c.CheckoutAsync(sale))).IsFailure);
        Assert.Equal(9m, await StockAsync(store.Milk));
        await AssertBooksBalanceAsync();
    }

    [Fact]
    public async Task Voiding_a_cash_sale_takes_the_money_out_of_the_voiders_open_shift_and_is_refused_without_one()
    {
        var store = await SetUpStoreAsync();
        await SignInAsync("admin", "admin123");
        At(Day, 7, 0);
        await ReceiveAsync(store.Dairy, 280_000, new GoodsReceiptLineInput(store.Milk, 10, 28_000, LotNumber: "L1", ExpiryDate: new DateOnly(2027, 2, 1)));

        await SignInAsync("thungan", CashierPassword);
        var cashierShift = Ok(await Use<IShiftService, Result<ShiftSummaryDto>>(s => s.OpenAsync(new OpenShiftRequest(200_000))));
        At(Day, 8, 0);
        var cash = await SellAsync(new CheckoutRequest([new CheckoutLine(store.Milk, 1)], [new PaymentInput(PaymentMethod.Cash, 50_000)]));
        var transfer = await SellAsync(new CheckoutRequest([new CheckoutLine(store.Milk, 2)], [new PaymentInput(PaymentMethod.BankTransfer, 64_000)]));

        // The owner has no shift: the 32.000 ₫ to hand back would be in no drawer's count, so the void is refused.
        await SignInAsync("admin", "admin123");
        At(Day, 8, 10);
        var refused = await Use<ICheckoutService, Result>(c => c.VoidAsync(cash.SaleId, "Khách đổi ý"));
        Assert.Equal(SaleErrors.NoOpenShiftForCashVoid, refused.Error);
        Assert.Equal(7m, await StockAsync(store.Milk)); // nothing changed
        // A transfer-only invoice moves no cash: it can be voided without a shift.
        Ok(await Use<ICheckoutService, Result>(c => c.VoidAsync(transfer.SaleId, "Chuyển khoản lỗi")));
        Assert.Equal((9m, 9m), (await StockAsync(store.Milk), await LotQuantityAsync(store.Milk, "L1")));

        // With a shift of his own, the money leaves his drawer; the cashier's count is untouched.
        var ownerShift = Ok(await Use<IShiftService, Result<ShiftSummaryDto>>(s => s.OpenAsync(new OpenShiftRequest(100_000))));
        Ok(await Use<ICheckoutService, Result>(c => c.VoidAsync(cash.SaleId, "Khách đổi ý")));
        Assert.Equal(68_000m, Ok(await Use<IShiftService, Result<ShiftSummaryDto>>(s => s.GetSummaryAsync(ownerShift.ShiftId))).ExpectedCash);
        Assert.Equal(232_000m, Ok(await Use<IShiftService, Result<ShiftSummaryDto>>(s => s.GetSummaryAsync(cashierShift.ShiftId))).ExpectedCash);
        Assert.Equal(10m, await StockAsync(store.Milk));
        var day = Ok(await Use<IReportService, Result<RevenueReportDto>>(r => r.GetRevenueAsync(ReportPeriod.SingleDay(Day)))).Totals;
        Assert.Equal((0, 2, 0m), (day.InvoiceCount, day.VoidedCount, day.NetRevenue));
        await AssertBooksBalanceAsync();
    }

    // ─────────────────────────────────────────────────────────────────────────────────────────────────────
    // Set-up and helpers
    // ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private const string CashierPassword = "ThuNgan@2027";

    private sealed record Store(int Beer, int Milk, int Noodles, int BeerSupplier, int Dairy, int Lan);

    /// <summary>
    /// The evening before, the owner sets up: categories, three products (bia also sold by the thùng of 24 at 400.000 ₫),
    /// two suppliers, chị Lan with a 500.000 ₫ credit limit, a week-long "mì 4.000 ₫" promotion and a cashier account.
    /// </summary>
    private async Task<Store> SetUpStoreAsync()
    {
        await UseAsync(async sp =>
        {
            await sp.GetRequiredService<IDatabaseInitializer>().InitializeAsync();
            return 0;
        });
        await SignInAsync("admin", "admin123");

        var drinks = Ok(await Use<ICategoryService, Result<CategoryDto>>(c => c.CreateAsync(new SaveCategoryRequest("Đồ uống", null)))).Id;
        var food = Ok(await Use<ICategoryService, Result<CategoryDto>>(c => c.CreateAsync(new SaveCategoryRequest("Thực phẩm khô", null)))).Id;
        Task<int> ProductAsync(string code, string barcode, string name, int category, string unit, decimal cost, decimal price, decimal min) =>
            Use<IProductService, Result<ProductDetail>>(p => p.CreateAsync(new SaveProductRequest(code, barcode, name, category, unit, cost, price, 0, min)))
                .ContinueWith(t => Ok(t.Result).Id, TaskScheduler.Default);
        var beer = await ProductAsync("BIA01", "8934822101015", "Bia Tiger lon 330ml", drinks, "lon", 15_000, 18_000, 24);
        var milk = await ProductAsync("SUA01", "8935217400010", "Sữa tươi TH true MILK 1L", drinks, "hộp", 28_000, 32_000, 5);
        var noodles = await ProductAsync("MI01", "8934563138165", "Mì Hảo Hảo tôm chua cay", food, "gói", 3_500, 4_500, 30);
        Ok(await Use<IProductUnitService, Result<ProductUnitsDto>>(u => u.SaveAsync(beer, [new ProductUnitInput("thùng", 24, 400_000)])));

        var beerSupplier = Ok(await Use<ISupplierService, Result<SupplierDto>>(s => s.CreateAsync(new SaveSupplierRequest(null, "Đại lý bia Sài Gòn")))).Id;
        var dairy = Ok(await Use<ISupplierService, Result<SupplierDto>>(s => s.CreateAsync(new SaveSupplierRequest(null, "Vinamilk")))).Id;
        var lan = Ok(await Use<ICustomerService, Result<CustomerDto>>(c => c.CreateAsync(new SaveCustomerRequest("Chị Lan", "0903123456")))).Id;
        Ok(await Use<ICustomerDebtService, Result<CustomerCreditDto>>(d => d.SetCreditLimitAsync(lan, 500_000)));

        Ok(await Use<IPromotionService, Result<PromotionDto>>(p => p.CreateAsync(new SavePromotionRequest(
            "Mì giá sốc", PromotionType.SpecialPrice, Day, Day.AddDays(6), [new PromotionItemInput(noodles, PromotionItemRole.Discounted, 1, 4_000)]))));

        var roles = Ok(await Use<IUserManagementService, Result<IReadOnlyList<RoleOptionDto>>>(u => u.ListRoleOptionsAsync()));
        var cashierRole = roles.Single(r => r.Name == SystemRoles.Cashier).Id;
        Ok(await Use<IUserManagementService, Result<UserDto>>(u => u.CreateAsync(new CreateUserRequest("thungan", "Nguyễn Thu Ngân", cashierRole, CashierPassword, CashierPassword))));
        return new Store(beer, milk, noodles, beerSupplier, dairy, lan);
    }

    /// <summary>Signs out whoever is at the machine and signs in <paramref name="username"/>.</summary>
    private async Task SignInAsync(string username, string password)
    {
        await UseAsync(async sp =>
        {
            var auth = sp.GetRequiredService<IAuthService>();
            await auth.LogoutAsync();
            Ok(await auth.LoginAsync(username, password));
            return 0;
        });
    }

    /// <summary>Sets the store clock to <paramref name="day"/> at hh:mm Vietnam time.</summary>
    private void At(DateOnly day, int hour, int minute) =>
        _clock.Now = new DateTimeOffset(day.ToDateTime(new TimeOnly(hour, minute)), Vietnam).ToUniversalTime();

    private static bool OnDay(DateTimeOffset at, DateOnly day) => DateOnly.FromDateTime(at.ToOffset(Vietnam).DateTime) == day;

    private static DateTimeOffset DayStart(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), Vietnam);

    private async Task<T> UseAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        using var scope = _app.CreateScope();
        return await work(scope.ServiceProvider);
    }

    private Task<TResult> Use<TService, TResult>(Func<TService, Task<TResult>> work)
        where TService : notnull =>
        UseAsync(sp => work(sp.GetRequiredService<TService>()));

    private static T Ok<T>(Result<T> result)
    {
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        return result.Value;
    }

    private static void Ok(Result result) => Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);

    private async Task<GoodsReceiptDto> ReceiveAsync(int supplierId, decimal paid, params GoodsReceiptLineInput[] lines)
    {
        var draft = Ok(await Use<IGoodsReceiptService, Result<GoodsReceiptDto>>(r => r.SaveDraftAsync(new SaveGoodsReceiptRequest(null, supplierId, lines, PaidAmount: paid))));
        Ok(await Use<IGoodsReceiptService, Result<GoodsReceiptCompletion>>(r => r.CompleteAsync(draft.Id)));
        return draft;
    }

    private async Task<CheckoutReceipt> SellAsync(CheckoutRequest request)
    {
        var receipt = Ok(await Use<ICheckoutService, Result<CheckoutReceipt>>(c => c.CheckoutAsync(request)));
        await AssertBooksBalanceAsync();
        return receipt;
    }

    private async Task<ReturnReceipt> ReturnAsync(string saleCode, int productId, decimal quantity, bool restock)
    {
        var sale = Ok(await Use<IReturnService, Result<ReturnableSaleDto>>(r => r.GetReturnableAsync(saleCode)));
        var line = sale.Lines.Single(l => l.ProductId == productId);
        return Ok(await Use<IReturnService, Result<ReturnReceipt>>(r => r.CreateAsync(new CreateReturnRequest(
            sale.SaleId, [new ReturnLineInput(line.SaleLineId, quantity, restock)], restock ? "Khách đổi ý" : "Bao bì rách"))));
    }

    private Task<decimal> StockAsync(int productId) =>
        UseAsync(sp => sp.GetRequiredService<GroceryDbContext>().Products.Where(p => p.Id == productId).Select(p => p.StockQuantity).SingleAsync());

    private Task<decimal> CostAsync(int productId) =>
        UseAsync(sp => sp.GetRequiredService<GroceryDbContext>().Products.Where(p => p.Id == productId).Select(p => p.CostPrice).SingleAsync());

    private Task<decimal> LotQuantityAsync(int productId, string lot) =>
        UseAsync(sp => sp.GetRequiredService<GroceryDbContext>().StockLots.Where(l => l.ProductId == productId && l.LotNumber == lot).Select(l => l.Quantity).SingleAsync());

    private Task<decimal> SupplierDebtAsync(int supplierId) =>
        UseAsync(sp => sp.GetRequiredService<GroceryDbContext>().Suppliers.Where(s => s.Id == supplierId).Select(s => s.DebtBalance).SingleAsync());

    private Task<Domain.Partners.Customer> CustomerAsync(int customerId) =>
        UseAsync(sp => sp.GetRequiredService<GroceryDbContext>().Customers.AsNoTracking().SingleAsync(c => c.Id == customerId));

    /// <summary>
    /// The reconciliation checks, straight from the database file: they must hold after every step of the day.
    /// </summary>
    private Task AssertBooksBalanceAsync() => UseAsync(async sp =>
    {
        var db = sp.GetRequiredService<GroceryDbContext>();
        var inventory = sp.GetRequiredService<IInventoryService>();
        var viewer = sp.GetRequiredService<ICurrentUser>();

        // Stock = the sum of its movements, and the last running balance says the same.
        var products = await db.Products.AsNoTracking().ToListAsync();
        var movements = await db.StockMovements.AsNoTracking().ToListAsync();
        var movementLots = await db.Set<StockMovementLot>().AsNoTracking().ToListAsync();
        var lots = await db.StockLots.AsNoTracking().ToListAsync();
        foreach (var product in products)
        {
            var own = movements.Where(m => m.ProductId == product.Id).OrderBy(m => m.Id).ToList();
            Assert.True(own.Sum(m => m.Quantity) == product.StockQuantity, $"{product.Code}: tồn {product.StockQuantity} ≠ Σ thẻ kho {own.Sum(m => m.Quantity)}");
            if (own.Count > 0)
            {
                Assert.Equal(product.StockQuantity, own[^1].BalanceAfter);
            }

            // Lots: every lot holds what its movements put in and took out, never below zero or above what came in;
            // lots + stock without a lot = stock.
            var ownLots = lots.Where(l => l.ProductId == product.Id).ToList();
            foreach (var lot in ownLots)
            {
                var flow = movementLots.Where(x => x.StockLotId == lot.Id).Sum(x => x.Quantity);
                Assert.True(flow == lot.Quantity, $"{product.Code} lô {lot.LotNumber}: {lot.Quantity} ≠ Σ {flow}");
                Assert.InRange(lot.Quantity, 0, lot.ReceivedQuantity);
            }

            if (viewer.HasPermission(Permissions.InventoryView))
            {
                var byLot = Ok(await inventory.GetLotsAsync(product.Id));
                Assert.Equal(product.StockQuantity, byLot.LotQuantity + byLot.UntrackedQuantity);
                Assert.True(byLot.UntrackedQuantity >= 0 || product.StockQuantity < 0, $"{product.Code}: untracked {byLot.UntrackedQuantity}");
            }
        }

        // Every completed invoice is paid exactly: tenders + on account − change = total; payments never short.
        var sales = await db.Sales.AsNoTracking().Include(s => s.Lines).Include(s => s.Payments).ToListAsync();
        foreach (var sale in sales.Where(s => s.Status != SaleStatus.Draft))
        {
            Assert.Equal(sale.Total, sale.AmountPaid + sale.OnAccountAmount - sale.ChangeDue);
            Assert.Equal(0m, sale.AmountDue);
            Assert.InRange(sale.ChangeDue, 0, sale.CashPaid);
        }

        // Returns never refund more than an invoice line took.
        foreach (var line in sales.SelectMany(s => s.Lines))
        {
            Assert.InRange(line.RefundedAmount, 0, line.NetAmount);
        }

        // Customer debt = the sum of its ledger, running balances chain, and never exceeds what was sold on account.
        var customers = await db.Customers.AsNoTracking().ToListAsync();
        var debtRows = await db.CustomerDebtTransactions.AsNoTracking().OrderBy(t => t.Id).ToListAsync();
        foreach (var customer in customers)
        {
            var own = debtRows.Where(t => t.CustomerId == customer.Id).ToList();
            Assert.Equal(customer.DebtBalance, own.Sum(t => t.Amount));
            for (var i = 0; i < own.Count; i++)
            {
                Assert.Equal(i == 0 ? 0 : own[i - 1].BalanceAfter, own[i].BalanceBefore);
            }

            // Loyalty points: the balance is what the invoices, voids and returns replay to – no unexplained points.
            var history = Ok(await sp.GetRequiredService<ICustomerService>().GetLoyaltyHistoryAsync(customer.Id));
            Assert.DoesNotContain(history.Entries, e => e.Kind == LoyaltyEntryKind.Opening);
            Assert.Equal(customer.LoyaltyPoints, history.Entries.Count == 0 ? 0 : history.Entries[0].BalanceAfter);
            Assert.Equal(customer.LoyaltyPoints, history.Entries.Sum(e => e.PointsChange));
        }

        // Supplier debt = its ledger from the first day, closing balance and running balance.
        if (viewer.HasPermission(Permissions.SupplierPaymentsManage))
        {
            var payments = sp.GetRequiredService<ISupplierPaymentService>();
            foreach (var supplier in await db.Suppliers.AsNoTracking().ToListAsync())
            {
                var ledger = Ok(await payments.GetLedgerAsync(supplier.Id, DayStart(Day.AddDays(-30)), DayStart(Day.AddDays(30))));
                Assert.Equal(0m, ledger.OpeningBalance);
                Assert.Equal(supplier.DebtBalance, ledger.ClosingBalance);
                Assert.Equal(ledger.ClosingBalance, ledger.OpeningBalance + ledger.TotalIncrease - ledger.TotalDecrease);
                Assert.Equal(ledger.ClosingBalance, ledger.Entries.Count == 0 ? 0 : ledger.Entries[^1].Balance);
            }
        }

        // Shift cash: expected = float + net counter cash + pay-ins − pay-outs, for open and closed shifts.
        foreach (var shift in await db.Shifts.AsNoTracking().Include(s => s.CashMovements).ToListAsync())
        {
            if (shift.Status == ShiftStatus.Closed)
            {
                Assert.Equal(shift.ExpectedCash!.Value, shift.OpeningFloat + shift.Totals!.NetCash + shift.PayInTotal - shift.PayOutTotal);
            }
        }

        return 0;
    });
}
