using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Reports;
using GroceryPOS.Application.Sales;
using GroceryPOS.Application.Sales.Receipts;
using GroceryPOS.Application.Tests.Fakes;
using GroceryPOS.Domain.Auditing;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Promotions;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Application.Tests;

/// <summary>Promotions at the till: cart, checkout, receipt, customer screen, returns and the revenue report agree.</summary>
public class PromotionCheckoutTests
{
    private static readonly DateOnly Today = new(2026, 12, 28); // Monday
    private static readonly TimeSpan Vietnam = TimeSpan.FromHours(7);

    private readonly InMemoryPromotionRepository _promotions = new();
    private readonly InMemoryProductRepository _products = new();
    private readonly InMemoryCustomerRepository _customers = new();
    private readonly InMemorySaleRepository _sales = new();
    private readonly InMemorySaleReturnRepository _returns = new();
    private readonly InMemoryStockMovementRepository _movements = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly UserSessionStore _session = new();
    private readonly RecordingAuditService _audit = new();
    private readonly FakeClock _clock = new();
    private readonly Product _milk;
    private readonly Product _noodles;
    private readonly Product _eggs;

    public PromotionCheckoutTests()
    {
        At(10, 0);
        _milk = new Product("SUA01", "Sữa TH 1L", 1, "hộp", 26_000, 32_000, VatRate.Five);
        _noodles = new Product("MI01", "Mì Hảo Hảo", 1, "gói", 3_200, 4_000);
        _eggs = new Product("TRUNG", "Trứng gà", 1, "quả", 2_800, 3_500);
        foreach (var product in new[] { _milk, _noodles, _eggs })
        {
            product.AdjustStock(100);
            _products.Add(product);
        }

        _session.SignIn(new UserSession(7, "thungan", "Trần Thị B", SystemRoles.Cashier,
            new HashSet<string> { Permissions.SalesCreate, Permissions.SalesDiscount, Permissions.ReturnsCreate, Permissions.ReportsView }, _clock.Now));
    }

    private void At(int hour, int minute) =>
        _clock.Now = new DateTimeOffset(Today.ToDateTime(new TimeOnly(hour, minute)), Vietnam).ToUniversalTime();

    private DateTime StoreNow() => _clock.GetUtcNow().ToOffset(Vietnam).DateTime;

    private Promotion AddPromotion(string code, string name, PromotionType type, IEnumerable<PromotionItemSpec> items,
        decimal? comboPrice = null, TimeOnly? from = null, TimeOnly? to = null)
    {
        var promotion = new Promotion(code, name, type, PromotionSchedule.Create(Today, Today.AddDays(6), startTime: from, endTime: to), items, comboPrice);
        _promotions.Add(promotion);
        return promotion;
    }

    private Promotion MilkWeek(TimeOnly? from = null, TimeOnly? to = null) =>
        AddPromotion("KM0001", "Tuần lễ sữa", PromotionType.SpecialPrice, [PromotionItemSpec.Discounted(_milk.Id, 28_000)], from: from, to: to);

    private Promotion NoodleEggGift() =>
        AddPromotion("KM0002", "Mua 2 mì tặng 1 trứng", PromotionType.BuyXGetY, [PromotionItemSpec.Buy(_noodles.Id, 2), PromotionItemSpec.Gift(_eggs.Id, 1)]);

    private PosCart Cart()
    {
        var cart = new PosCart();
        var rules = _promotions.All.Where(p => p.Schedule.IncludesDate(Today) && !p.IsStopped).Select(p => p.ToRule()).ToList();
        cart.SetPromotions(rules, StoreNow);
        return cart;
    }

    private CheckoutService Checkout(bool withPromotions = true) =>
        new(_sales, _products, _movements, _customers, new InvoiceNumberGenerator(_sales), _uow, _session, _audit, _clock,
            promotions: withPromotions ? _promotions : null);

    private PosProductDto Dto(Product product) => PosLookupService.ToDto(product);

    [Fact]
    public async Task Cart_and_checkout_agree_to_the_dong_with_promotions_discounts_and_points()
    {
        MilkWeek();
        NoodleEggGift();
        AddPromotion("KM0003", "Combo", PromotionType.ComboPrice, [PromotionItemSpec.ComboPart(_eggs.Id, 1), PromotionItemSpec.ComboPart(_milk.Id, 1)], 30_000);
        var member = new Domain.Partners.Customer("KH001", "Nguyễn Văn A", "0901234567");
        member.RecordPurchase(1_230_000, Domain.Partners.LoyaltyPolicy.Default);
        _customers.Add(member);

        var cart = Cart();
        cart.Add(Dto(_milk), 3);
        cart.Add(Dto(_noodles), 5);
        cart.Add(Dto(_eggs), 2);
        cart.SetInvoiceDiscount(DiscountInput.Amount(3_333));
        cart.AttachCustomer(PosCustomer.From(member));
        cart.RedeemPoints(20);
        cart.SetCashTendered(200_000);

        var receipt = (await Checkout().CheckoutAsync(cart.BuildRequest().Value)).Value;
        var sale = _sales.All.Single();

        Assert.Equal(cart.PromotionDiscountTotal, receipt.PromotionDiscount);
        Assert.True(receipt.PromotionDiscount > 0);
        Assert.Equal(cart.Total, receipt.Total);
        Assert.Equal(cart.Change, receipt.Change);
        Assert.Equal(cart.Lines.Select(l => l.PromotionDiscount), sale.Lines.Select(l => l.PromotionDiscount));
        Assert.Equal(sale.Total, sale.Lines.Sum(l => l.FinalAmount));
        Assert.Equal(97m, _milk.StockQuantity); // promotions never change what leaves the shelf
        Assert.Equal(98m, _eggs.StockQuantity);
        Assert.Contains("khuyến mãi", _audit.Entries.Single(e => e.Action == AuditActions.SaleCompleted).Details);
    }

    [Fact]
    public async Task Promotions_need_no_discount_permission()
    {
        MilkWeek();
        _session.SignIn(new UserSession(8, "tn2", "Thu ngân 2", SystemRoles.Cashier, new HashSet<string> { Permissions.SalesCreate }, _clock.Now));
        var cart = Cart();
        cart.Add(Dto(_milk), 2);

        var result = await Checkout().CheckoutAsync(cart.BuildRequest().Value);

        Assert.True(result.IsSuccess);
        Assert.Equal(56_000m, result.Value.Total);
    }

    [Fact]
    public async Task A_promotion_that_ended_while_the_customer_waited_stops_the_payment_and_nothing_is_saved()
    {
        MilkWeek(new TimeOnly(17, 0), new TimeOnly(19, 0));
        At(18, 59);
        var cart = Cart();
        cart.Add(Dto(_milk), 2);
        Assert.Equal(56_000m, cart.Total);
        var request = cart.BuildRequest().Value;

        At(19, 1);
        var result = await Checkout().CheckoutAsync(request);

        Assert.Equal(SaleErrors.TotalChangedCode, result.Error.Code);
        Assert.Contains("56.000 ₫", result.Error.Message);
        Assert.Contains("64.000 ₫", result.Error.Message);
        Assert.Empty(_sales.All);
        Assert.Equal(100m, _milk.StockQuantity);
        Assert.Equal(0, _uow.SaveCount);

        // The till prices the cart again at the new time; then the payment goes through at the shelf price.
        Assert.True(cart.Reprice());
        Assert.Equal(64_000m, cart.Total);
        Assert.False(cart.Reprice());
        var paid = await Checkout().CheckoutAsync(cart.BuildRequest().Value);
        Assert.Equal(64_000m, paid.Value.Total);
    }

    [Fact]
    public async Task A_promotion_stopped_on_another_screen_is_caught_at_payment()
    {
        var promotion = MilkWeek();
        var cart = Cart();
        cart.Add(Dto(_milk), 1);
        promotion.Stop(_clock.GetUtcNow(), Vietnam, "Quản lý");

        var result = await Checkout().CheckoutAsync(cart.BuildRequest().Value);

        Assert.Equal(SaleErrors.TotalChangedCode, result.Error.Code);
    }

    [Fact]
    public async Task A_request_without_the_total_shown_is_still_priced_with_promotions()
    {
        MilkWeek();
        var request = new CheckoutRequest([new CheckoutLine(_milk.Id, 2)], [new PaymentInput(PaymentMethod.Cash, 100_000)]);

        var receipt = (await Checkout().CheckoutAsync(request)).Value;

        Assert.Equal(56_000m, receipt.Total);
        Assert.Equal(44_000m, receipt.Change);
        Assert.Equal(8_000m, receipt.PromotionDiscount);
    }

    [Fact]
    public async Task A_price_changed_while_scanning_is_caught_too()
    {
        var cart = Cart();
        cart.Add(Dto(_noodles), 10);
        _noodles.ChangePrices(_noodles.CostPrice, 4_500);

        var result = await Checkout(withPromotions: false).CheckoutAsync(cart.BuildRequest().Value);

        Assert.Equal(SaleErrors.TotalChangedCode, result.Error.Code);
        Assert.Empty(_sales.All);
    }

    [Fact]
    public void Cart_lines_show_the_promotion_and_a_manual_discount_replaces_it()
    {
        MilkWeek();
        var cart = Cart();
        var line = cart.Add(Dto(_milk), 2);

        Assert.Equal(8_000m, line.PromotionDiscount);
        Assert.Equal("KM −8.000 ₫", line.DiscountText);
        Assert.Equal("KM0001 · Tuần lễ sữa", line.PromotionText);
        Assert.Equal("KM0001", Assert.Single(cart.AppliedPromotions).Code);

        cart.SetLineDiscount(line, DiscountInput.Percent(10));
        Assert.Equal(0m, line.PromotionDiscount);
        Assert.False(line.HasPromotion);
        Assert.Empty(cart.AppliedPromotions);
        Assert.Equal("10%", line.DiscountText);
        Assert.Equal(57_600m, cart.Total);
        Assert.True(cart.HasDiscounts);

        cart.SetLineDiscount(line, null);
        Assert.Equal(56_000m, cart.Total);
    }

    [Fact]
    public void Bought_lines_of_a_gift_promotion_are_marked_and_scanning_the_gift_later_applies_it()
    {
        NoodleEggGift();
        var cart = Cart();
        var noodles = cart.Add(Dto(_noodles), 2);
        Assert.False(noodles.HasPromotion);

        var egg = cart.Add(Dto(_eggs));
        Assert.Equal(3_500m, cart.PromotionDiscountTotal);
        Assert.Equal(8_000m, cart.Total);
        Assert.True(noodles.HasPromotion);
        Assert.True(egg.HasPromotion);

        cart.Remove(noodles);
        Assert.Equal(0m, cart.PromotionDiscountTotal);
        Assert.False(egg.HasPromotion);
    }

    [Fact]
    public void Cart_without_promotions_is_priced_as_before()
    {
        var cart = new PosCart();
        var line = cart.Add(Dto(_milk), 2);
        Assert.Equal(64_000m, cart.Total);
        Assert.Equal(string.Empty, line.DiscountText);
        Assert.False(cart.Reprice());
        Assert.Equal(64_000m, cart.BuildRequest().Value.ExpectedTotal);
    }

    [Fact]
    public void Customer_screen_shows_the_promotion_on_the_line_and_the_saving()
    {
        MilkWeek();
        var cart = Cart();
        var line = cart.Add(Dto(_milk), 2);

        var state = CustomerDisplayState.FromCart(cart, "Tạp hóa Minh Anh", line);

        Assert.Contains("KM −8.000 ₫", Assert.Single(state.Lines).Detail);
        Assert.Equal("56.000 ₫", state.Lines[0].Amount);
        Assert.Contains("KM: Tuần lễ sữa", state.LastItemDetail);
        Assert.Equal("Tiết kiệm 8.000 ₫ (khuyến mãi 8.000 ₫)", state.DiscountText);
    }

    [Fact]
    public async Task Receipt_lists_each_promotion_and_the_saving()
    {
        MilkWeek();
        NoodleEggGift();
        var cart = Cart();
        cart.Add(Dto(_milk), 2);
        cart.Add(Dto(_noodles), 2);
        cart.Add(Dto(_eggs), 1);
        var paid = (await Checkout().CheckoutAsync(cart.BuildRequest().Value)).Value;
        var receipts = new ReceiptService(_sales, new InMemoryUserRepository(), _customers, _uow, _session, _audit, _clock);

        var receipt = (await receipts.GetForSaleAsync(paid.SaleId)).Value;
        var text = ReceiptFormatter.ToText(ReceiptFormatter.Format(receipt));

        Assert.Equal(11_500m, receipt.PromotionTotal);
        Assert.Equal(["KM0001", "KM0002"], receipt.Promotions!.Select(p => p.Code));
        Assert.Equal(8_000m, receipt.Items[0].PromotionAmount);
        Assert.Equal("KM0001", receipt.Items[0].PromotionCode);
        Assert.Contains("Khuyến mãi KM0001", text);
        Assert.Contains("KM KM0002 Mua 2 mì tặng 1 trứng", text);
        Assert.Contains("Quý khách đã tiết kiệm 11.500 ₫", text);
        Assert.Equal(receipt.Total, receipt.Items.Sum(i => i.Amount));
    }

    [Fact]
    public async Task Return_refunds_the_promoted_price_and_the_revenue_report_shows_the_promotions()
    {
        MilkWeek();
        var cart = Cart();
        var milkLine = cart.Add(Dto(_milk), 3);
        cart.Add(Dto(_noodles), 5);
        var paid = (await Checkout().CheckoutAsync(cart.BuildRequest().Value)).Value;
        var sale = _sales.All.Single();

        var returns = new ReturnService(_sales, _returns, _products, _movements, _customers, _uow, _session, _audit, _clock);
        var refund = await returns.CreateAsync(new CreateReturnRequest(
            sale.Id, [new ReturnLineInput(sale.Lines.Single(l => l.ProductId == _milk.Id).Id, 1)], "Hỏng"));
        Assert.True(refund.IsSuccess);
        Assert.Equal(28_000m, _returns.All.Single().RefundTotal);

        var report = new ReportService(_sales, _returns, _products, new InMemoryCategoryRepository(), _session, _clock);
        var day = (await report.GetRevenueAsync(ReportPeriod.SingleDay(Today))).Value.Totals;

        Assert.Equal(12_000m, day.PromotionTotal);
        Assert.Equal(12_000m, day.DiscountTotal);
        Assert.Equal(paid.Total, day.SalesTotal);
        Assert.Equal(paid.Total - 28_000m, day.NetRevenue);
        Assert.Equal(day.GrossAmount - day.DiscountTotal, day.SalesTotal);
        Assert.Equal(3m, milkLine.Quantity);
    }
}
