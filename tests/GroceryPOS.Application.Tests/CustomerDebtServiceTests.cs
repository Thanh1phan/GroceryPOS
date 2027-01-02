using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Partners;
using GroceryPOS.Application.Sales;
using GroceryPOS.Application.Sales.Receipts;
using GroceryPOS.Application.Tests.Fakes;
using GroceryPOS.Domain.Auditing;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Partners;
using GroceryPOS.Domain.Sales;
using GroceryPOS.Domain.Shifts;

namespace GroceryPOS.Application.Tests;

public class CustomerDebtServiceTests
{
    private readonly InMemorySaleRepository _sales = new();
    private readonly InMemorySaleReturnRepository _returns = new();
    private readonly InMemoryProductRepository _products = new();
    private readonly InMemoryCustomerRepository _customers = new();
    private readonly InMemoryStockMovementRepository _movements = new();
    private readonly InMemoryCustomerPaymentRepository _payments = new();
    private readonly InMemoryCustomerDebtJournal _journal = new();
    private readonly InMemoryShiftRepository _shifts = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly UserSessionStore _session = new();
    private readonly RecordingAuditService _audit = new();
    private readonly FakeClock _clock = new(); // 2026-10-08 09:00 in Vietnam
    private readonly Product _rice;
    private readonly Customer _neighbour;
    private readonly Customer _walkIn;

    public CustomerDebtServiceTests()
    {
        _rice = new Product("GAO01", "Gạo ST25 túi 5kg", 1, "túi", costPrice: 150_000, sellPrice: 180_000);
        _rice.AdjustStock(50);
        _products.Add(_rice);

        _neighbour = new Customer("KH001", "Cô Ba tạp hóa", "0901234567");
        _neighbour.SetCreditLimit(500_000);
        _customers.Add(_neighbour);

        _walkIn = new Customer("KH002", "Anh Tư", "0912345678");
        _customers.Add(_walkIn);

        SignIn(Permissions.SalesCreate, Permissions.SalesOnCredit, Permissions.CustomerDebtCollect, Permissions.ReturnsCreate);
    }

    private void SignIn(params string[] permissions) =>
        _session.SignIn(new UserSession(7, "thungan", "Trần Thị B", SystemRoles.Cashier, permissions.ToHashSet(), _clock.Now));

    private CheckoutService Checkout(SalesOptions? options = null) =>
        new(_sales, _products, _movements, _customers, new InvoiceNumberGenerator(_sales), _uow, _session, _audit, _clock, options, _shifts, _journal);

    private ReturnService Returns(SalesOptions? options = null) =>
        new(_sales, _returns, _products, _movements, _customers, _uow, _session, _audit, _clock, options, _shifts, _journal);

    private CustomerDebtService Debts(SalesOptions? options = null) =>
        new(_customers, _payments, _journal, _uow, _session, _audit, _clock, options, _shifts);

    private static readonly SalesOptions ShiftOptional = SalesOptions.Default with { RequireOpenShift = false };

    /// <summary>Sells <paramref name="bags"/> bags of rice (180.000 each), paying <paramref name="cash"/> and putting the rest on account.</summary>
    private Task<Result<CheckoutReceipt>> SellOnAccountAsync(int bags, decimal cash, Customer? customer = null)
    {
        customer ??= _neighbour;
        var total = bags * 180_000m;
        var payments = cash > 0 ? new[] { new PaymentInput(PaymentMethod.Cash, cash) } : Array.Empty<PaymentInput>();
        return Checkout(ShiftOptional).CheckoutAsync(new CheckoutRequest(
            new[] { new CheckoutLine(_rice.Id, bags) }, payments, customer.Id, OnAccountAmount: total - cash));
    }

    private Shift OpenShift()
    {
        var shift = new Shift("CA261008-0001", 7, _clock.Now, 500_000);
        _shifts.Add(shift);
        return shift;
    }

    [Fact]
    public async Task Checkout_on_account_raises_the_debt_and_journals_it()
    {
        var result = await SellOnAccountAsync(bags: 2, cash: 60_000);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(300_000m, result.Value.OnAccountAmount);
        Assert.Equal(300_000m, result.Value.CustomerDebtBalance);
        Assert.Equal(0m, result.Value.Change);
        Assert.Equal(300_000m, _neighbour.DebtBalance);

        var row = Assert.Single(_journal.All);
        Assert.Equal(CustomerDebtKind.Sale, row.Kind);
        Assert.Equal(result.Value.Code, row.DocumentCode);
        Assert.Contains("ghi nợ 300.000 ₫", _audit.Entries.Single(e => e.Action == AuditActions.SaleCompleted).Details);
    }

    [Fact]
    public async Task Checkout_on_account_is_refused_over_the_limit_without_permission_or_customer_and_changes_nothing()
    {
        var overLimit = await SellOnAccountAsync(bags: 3, cash: 0); // 540.000 > 500.000
        Assert.Equal("customer.credit_limit", overLimit.Error.Code);

        var noCredit = await SellOnAccountAsync(bags: 1, cash: 0, customer: _walkIn);
        Assert.Equal("customer.credit", noCredit.Error.Code);

        var anonymous = await Checkout(ShiftOptional).CheckoutAsync(new CheckoutRequest(
            new[] { new CheckoutLine(_rice.Id, 1) }, Array.Empty<PaymentInput>(), OnAccountAmount: 180_000));
        Assert.Equal("sale.on_account", anonymous.Error.Code);

        SignIn(Permissions.SalesCreate);
        Assert.Equal(SaleErrors.OnAccountNotAllowed, (await SellOnAccountAsync(bags: 1, cash: 0)).Error);

        Assert.Empty(_sales.All);
        Assert.Empty(_journal.All);
        Assert.Equal(0m, _neighbour.DebtBalance);
        Assert.Equal(50m, _rice.StockQuantity);
        Assert.Equal(0, _uow.SaveCount);
    }

    [Fact]
    public async Task Checkout_without_the_journal_refuses_on_account_but_still_sells_for_cash()
    {
        var sut = new CheckoutService(_sales, _products, _movements, _customers, new InvoiceNumberGenerator(_sales), _uow, _session, _audit, _clock, ShiftOptional);

        var onAccount = await sut.CheckoutAsync(new CheckoutRequest(
            new[] { new CheckoutLine(_rice.Id, 1) }, Array.Empty<PaymentInput>(), _neighbour.Id, OnAccountAmount: 180_000));
        Assert.Equal(SaleErrors.OnAccountUnavailable, onAccount.Error);

        var cash = await sut.CheckoutAsync(new CheckoutRequest(
            new[] { new CheckoutLine(_rice.Id, 1) }, new[] { new PaymentInput(PaymentMethod.Cash, 200_000) }, _neighbour.Id));
        Assert.True(cash.IsSuccess);
        Assert.Null(cash.Value.CustomerDebtBalance);
    }

    [Fact]
    public async Task Void_takes_the_unpaid_part_off_the_account()
    {
        var sale = await SellOnAccountAsync(bags: 2, cash: 60_000); // debt 300.000
        await Debts(ShiftOptional).CollectAsync(new CustomerPaymentRequest(_neighbour.Id, 100_000)); // debt 200.000
        SignIn(Permissions.SalesVoid);

        var result = await Checkout(ShiftOptional).VoidAsync(sale.Value.SaleId, "Bán nhầm");

        Assert.True(result.IsSuccess);
        Assert.Equal(0m, _neighbour.DebtBalance);
        var reversal = _journal.All.Single(t => t.Kind == CustomerDebtKind.SaleVoid);
        Assert.Equal(-200_000m, reversal.Amount);
        Assert.Contains("cần hoàn lại cho khách", _audit.Entries.Single(e => e.Action == AuditActions.SaleVoided).Details);
    }

    [Fact]
    public async Task Void_of_an_invoice_with_drawer_cash_needs_the_voiders_open_shift_and_changes_nothing_without_it()
    {
        var withCash = await SellOnAccountAsync(bags: 1, cash: 30_000);      // 30.000 in the drawer, 150.000 on account
        var onAccount = await SellOnAccountAsync(bags: 1, cash: 0);          // no cash at all → debt 330.000
        SignIn(Permissions.SalesVoid);

        var refused = await Checkout().VoidAsync(withCash.Value.SaleId, "Bán nhầm");
        Assert.Equal(SaleErrors.NoOpenShiftForCashVoid, refused.Error);
        Assert.Equal(SaleStatus.Completed, _sales.All.Single(s => s.Id == withCash.Value.SaleId).Status);
        Assert.Equal(330_000m, _neighbour.DebtBalance);
        Assert.DoesNotContain(_audit.Entries, e => e.Action == AuditActions.SaleVoided);

        // Nothing leaves the drawer: no shift needed.
        Assert.True((await Checkout().VoidAsync(onAccount.Value.SaleId, "Bán nhầm")).IsSuccess);
        Assert.Equal(150_000m, _neighbour.DebtBalance);

        OpenShift();
        Assert.True((await Checkout().VoidAsync(withCash.Value.SaleId, "Bán nhầm")).IsSuccess);
        Assert.Equal(0m, _neighbour.DebtBalance);
    }

    [Fact]
    public async Task Return_of_an_on_account_sale_cancels_debt_before_paying_money_and_the_slip_says_so()
    {
        var sale = await SellOnAccountAsync(bags: 2, cash: 200_000); // debt 160.000
        var saleId = sale.Value.SaleId;
        var lineId = _sales.All.Single().Lines.Single().Id;

        var result = await Returns(ShiftOptional).CreateAsync(new CreateReturnRequest(
            saleId, new[] { new ReturnLineInput(lineId, 1) }, "Túi rách"));

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(180_000m, result.Value.RefundTotal);
        Assert.Equal(160_000m, result.Value.DebtOffset);
        Assert.Equal(20_000m, result.Value.MoneyRefunded);
        Assert.Equal(0m, result.Value.CustomerDebtBalance);
        Assert.Equal(0m, _neighbour.DebtBalance);
        Assert.Equal(160_000m, _returns.All.Single().DebtOffset);
        Assert.Equal(-160_000m, _journal.All.Single(t => t.Kind == CustomerDebtKind.SaleReturn).Amount);

        var slip = ReturnSlipFormatter.Format(result.Value, StoreProfile.Default, "Trần Thị B", 42, TimeSpan.FromHours(7))
            .Select(l => l.Text).ToList();
        Assert.Contains(slip, l => l.Contains("Trừ vào công nợ:") && l.Contains("160.000"));
        Assert.Contains(slip, l => l.Contains("TIỀN HOÀN KHÁCH") && l.Contains("20.000"));
    }

    [Fact]
    public async Task Return_fully_set_against_debt_needs_no_open_shift_for_a_cash_refund()
    {
        var sale = await SellOnAccountAsync(bags: 2, cash: 0); // debt 360.000
        var lineId = _sales.All.Single().Lines.Single().Id;

        var result = await Returns(SalesOptions.Default).CreateAsync(new CreateReturnRequest(
            sale.Value.SaleId, new[] { new ReturnLineInput(lineId, 1) }, "Đổi ý"));

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(0m, result.Value.MoneyRefunded);
        Assert.Equal(180_000m, _neighbour.DebtBalance);
    }

    [Fact]
    public async Task Cash_collection_goes_into_the_open_shift_and_numbers_daily()
    {
        await SellOnAccountAsync(bags: 2, cash: 0); // debt 360.000
        var shift = OpenShift();

        var first = await Debts().CollectAsync(new CustomerPaymentRequest(_neighbour.Id, 100_000, Note: "Trả bớt"));

        Assert.True(first.IsSuccess, first.Error.Message);
        Assert.Equal("PT261008-0001", first.Value.Code);
        Assert.Equal(360_000m, first.Value.DebtBefore);
        Assert.Equal(260_000m, first.Value.DebtAfter);
        Assert.Equal(shift.Id, first.Value.ShiftId);
        var payIn = Assert.Single(shift.CashMovements);
        Assert.Equal(CashMovementType.PayIn, payIn.Type);
        Assert.Equal(100_000m, payIn.Amount);
        Assert.Contains("PT261008-0001", payIn.Reason);
        Assert.Contains(AuditActions.CustomerDebtCollected, _audit.Actions);

        var transfer = await Debts().CollectAsync(new CustomerPaymentRequest(_neighbour.Id, 60_000, PaymentMethod.BankTransfer, "FT123"));
        Assert.Equal("PT261008-0002", transfer.Value.Code);
        Assert.Null(transfer.Value.ShiftId);
        Assert.Single(shift.CashMovements);
        Assert.Equal(200_000m, _neighbour.DebtBalance);
    }

    [Fact]
    public async Task Collection_is_validated_before_anything_changes()
    {
        await SellOnAccountAsync(bags: 1, cash: 0); // debt 180.000
        var before = _uow.SaveCount;

        Assert.Equal(CustomerDebtErrors.NoOpenShiftForCash, (await Debts().CollectAsync(new CustomerPaymentRequest(_neighbour.Id, 10_000))).Error);
        Assert.Equal(CustomerDebtErrors.NoDebt, (await Debts().CollectAsync(new CustomerPaymentRequest(_walkIn.Id, 10_000))).Error);
        Assert.Equal(
            CustomerDebtErrors.DebtChangedCode,
            (await Debts(ShiftOptional).CollectAsync(new CustomerPaymentRequest(_neighbour.Id, 10_000, ExpectedDebt: 100_000))).Error.Code);
        Assert.Equal("customer_payment.amount", (await Debts(ShiftOptional).CollectAsync(new CustomerPaymentRequest(_neighbour.Id, 180_001))).Error.Code);

        SignIn(Permissions.SalesCreate);
        Assert.Equal(CustomerDebtErrors.CollectForbidden, (await Debts(ShiftOptional).CollectAsync(new CustomerPaymentRequest(_neighbour.Id, 10_000))).Error);
        Assert.Equal(CustomerDebtErrors.ViewForbidden, (await Debts().ListReceivablesAsync()).Error);
        Assert.True((await Debts().GetCreditAsync(_neighbour.Id)).IsSuccess); // the POS can still show the debt

        Assert.Empty(_payments.All);
        Assert.Equal(180_000m, _neighbour.DebtBalance);
        Assert.Equal(before, _uow.SaveCount);
    }

    [Fact]
    public async Task Cancelling_a_cash_collection_restores_the_debt_and_takes_the_cash_back_out_of_the_open_shift()
    {
        await SellOnAccountAsync(bags: 2, cash: 0); // debt 360.000
        var shift = OpenShift();
        var paid = await Debts().CollectAsync(new CustomerPaymentRequest(_neighbour.Id, 100_000));

        Assert.Equal(CustomerDebtErrors.CreditForbidden, (await Debts().CancelPaymentAsync(paid.Value.Id, "Nhầm")).Error);

        SignIn(Permissions.CustomerCreditManage);
        var cancelled = await Debts().CancelPaymentAsync(paid.Value.Id, "Thu nhầm khách");

        Assert.True(cancelled.IsSuccess, cancelled.Error.Message);
        Assert.True(cancelled.Value.IsCancelled);
        Assert.Equal(360_000m, _neighbour.DebtBalance);
        Assert.Equal(0m, shift.PayInTotal - shift.PayOutTotal);
        Assert.Contains("chi lại 100.000 ₫ từ két", _audit.Entries.Single(e => e.Action == AuditActions.CustomerPaymentCancelled).Details);
        Assert.Equal("customer_payment.cancelled", (await Debts().CancelPaymentAsync(paid.Value.Id, "Lần nữa")).Error.Code);
    }

    [Fact]
    public async Task Credit_limit_and_adjustments_need_the_credit_permission_and_are_audited()
    {
        Assert.Equal(CustomerDebtErrors.CreditForbidden, (await Debts().SetCreditLimitAsync(_walkIn.Id, 200_000)).Error);
        Assert.Equal(CustomerDebtErrors.CreditForbidden, (await Debts().AdjustDebtAsync(_walkIn.Id, 50_000, "Nợ cũ")).Error);

        SignIn(Permissions.CustomerCreditManage);
        var limit = await Debts().SetCreditLimitAsync(_walkIn.Id, 200_000);
        Assert.True(limit.Value.AllowsCredit);
        Assert.Equal(200_000m, limit.Value.AvailableCredit);
        Assert.Contains("0 ₫ → 200.000 ₫", _audit.Entries.Single(e => e.Action == AuditActions.CustomerCreditLimitChanged).Details);

        var opening = await Debts().AdjustDebtAsync(_walkIn.Id, 250_000, "Nợ cũ sổ tay tháng 9");
        Assert.True(opening.Value.IsOverLimit);
        Assert.Equal(0m, opening.Value.AvailableCredit);
        Assert.Contains(AuditActions.CustomerDebtAdjusted, _audit.Actions);

        Assert.Equal("customer_debt.reason", (await Debts().AdjustDebtAsync(_walkIn.Id, 10_000, " ")).Error.Code);
        Assert.Equal("customer.credit_limit", (await Debts().SetCreditLimitAsync(_walkIn.Id, -1)).Error.Code);
    }

    [Fact]
    public async Task Receivables_list_debtors_largest_first_with_totals_search_and_last_activity()
    {
        await SellOnAccountAsync(bags: 1, cash: 0); // Cô Ba 180.000
        SignIn(Permissions.CustomerCreditManage);
        _clock.Advance(TimeSpan.FromHours(2));
        await Debts().AdjustDebtAsync(_walkIn.Id, 250_000, "Nợ cũ"); // Anh Tư 250.000, no limit → over limit

        var all = (await Debts().ListReceivablesAsync()).Value;

        Assert.Equal(new[] { "Anh Tư", "Cô Ba tạp hóa" }, all.Items.Select(i => i.Name));
        Assert.Equal(430_000m, all.TotalDebt);
        Assert.Equal(1, all.OverLimitCount);
        Assert.Equal(_clock.Now, all.Items[0].LastActivityAt);

        var searched = (await Debts().ListReceivablesAsync("co ba")).Value;
        Assert.Equal("KH001", Assert.Single(searched.Items).Code);
    }

    [Fact]
    public async Task Ledger_shows_opening_running_and_closing_balances_for_the_period()
    {
        await SellOnAccountAsync(bags: 1, cash: 0); // day 1: +180.000
        _clock.Advance(TimeSpan.FromDays(1));
        var dayTwo = _clock.Now;
        await SellOnAccountAsync(bags: 1, cash: 80_000); // day 2: +100.000 → 280.000
        _clock.Advance(TimeSpan.FromHours(1));
        await Debts(ShiftOptional).CollectAsync(new CustomerPaymentRequest(_neighbour.Id, 150_000)); // → 130.000
        _clock.Advance(TimeSpan.FromDays(1));
        await Debts(ShiftOptional).CollectAsync(new CustomerPaymentRequest(_neighbour.Id, 30_000)); // day 3, outside

        var ledger = (await Debts().GetLedgerAsync(_neighbour.Id, dayTwo, dayTwo.AddDays(1))).Value;

        Assert.Equal(180_000m, ledger.OpeningBalance);
        Assert.Equal(100_000m, ledger.TotalIncrease);
        Assert.Equal(150_000m, ledger.TotalDecrease);
        Assert.Equal(130_000m, ledger.ClosingBalance);
        Assert.Equal(new[] { "Bán ghi nợ", "Thu nợ" }, ledger.Entries.Select(e => e.KindName));
        Assert.Equal(new[] { 280_000m, 130_000m }, ledger.Entries.Select(e => e.Balance));

        Assert.Equal(CustomerDebtErrors.InvalidPeriod, (await Debts().GetLedgerAsync(_neighbour.Id, dayTwo, dayTwo)).Error);

        var payments = (await Debts().SearchPaymentsAsync(new CustomerDebtFilter(CustomerId: _neighbour.Id))).Value;
        Assert.Equal(new[] { 30_000m, 150_000m }, payments.Select(p => p.Amount));
        Assert.All(payments, p => Assert.Equal("Cô Ba tạp hóa", p.CustomerName));
    }

    [Fact]
    public async Task Shift_totals_count_only_money_actually_refunded()
    {
        var shift = OpenShift();
        var sale = await SellOnAccountAsync(bags: 2, cash: 200_000); // debt 160.000
        var lineId = _sales.All.Single().Lines.Single().Id;
        await Returns().CreateAsync(new CreateReturnRequest(sale.Value.SaleId, new[] { new ReturnLineInput(lineId, 1) }, "Túi rách"));

        SignIn(Permissions.ShiftsManage);
        var shiftService = new Application.Shifts.ShiftService(_shifts, _sales, _returns, new InMemoryUserRepository(), _uow, _session, _audit, _clock);
        var totals = (await shiftService.GetCurrentAsync()).Value.Current!.Totals;

        Assert.Equal(200_000m, totals.CashSales);
        Assert.Equal(20_000m, totals.CashRefunds);
        Assert.Equal(shift.Id, _shifts.All.Single().Id);
    }

    [Fact]
    public async Task Shift_and_daily_report_split_sales_on_account_from_the_money_received()
    {
        OpenShift();
        var sale = await SellOnAccountAsync(bags: 2, cash: 60_000); // 300.000 on account
        var lineId = _sales.All.Single().Lines.Single().Id;
        await Returns().CreateAsync(new CreateReturnRequest(sale.Value.SaleId, new[] { new ReturnLineInput(lineId, 1) }, "Túi rách"));

        SignIn(Permissions.ShiftsManage, Permissions.ReportsView);
        var shifts = new Application.Shifts.ShiftService(_shifts, _sales, _returns, new InMemoryUserRepository(), _uow, _session, _audit, _clock);
        var totals = (await shifts.GetCurrentAsync()).Value.Current!.Totals;

        Assert.Equal(60_000m, totals.CashSales);
        Assert.Equal(300_000m, totals.OnAccountSales);
        Assert.Equal(0m, totals.CashRefunds);
        Assert.Equal(180_000m, totals.DebtRefunds);
        Assert.Equal(180_000m, totals.NetRevenue); // the returned bag is no revenue, although no money moved
        Assert.Equal(60_000m, totals.NetCash);

        var reports = new Application.Reports.ReportService(_sales, _returns, _products, new InMemoryCategoryRepository(), _session, _clock);
        var day = (await reports.GetRevenueAsync(Application.Reports.ReportPeriod.SingleDay(new DateOnly(2026, 10, 8)))).Value.Totals;
        Assert.Equal(60_000m, day.CashCollected);
        Assert.Equal(300_000m, day.OnAccountSales);
        Assert.Equal(day.SalesTotal, day.CashCollected + day.TransferCollected + day.CardCollected + day.OnAccountSales);
        Assert.Equal(totals.NetRevenue, day.NetRevenue);
    }

    [Fact]
    public async Task Receipt_shows_the_debt_after_the_sale_but_a_reprint_only_the_amount_put_on_account()
    {
        var sale = await SellOnAccountAsync(bags: 2, cash: 60_000);
        var receipts = new Application.Sales.Receipts.ReceiptService(
            _sales, new InMemoryUserRepository(), _customers, _uow, _session, _audit, _clock);
        SignIn(Permissions.SalesCreate);

        var receipt = (await receipts.GetForSaleAsync(sale.Value.SaleId)).Value;
        Assert.Equal(300_000m, receipt.OnAccountAmount);
        Assert.Equal(300_000m, receipt.DebtBalance);

        var reprint = (await receipts.ReprintAsync(sale.Value.Code)).Value;
        Assert.Equal(300_000m, reprint.OnAccountAmount);
        Assert.Null(reprint.DebtBalance);
    }
}
