using GroceryPOS.Application.Sales;
using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Application.Tests;

/// <summary>"Ghi nợ" at the counter: the cart, the customer screen and the request sent to checkout.</summary>
public class PosCartCreditTests
{
    private static readonly PosProductDto Rice = new(1, "GAO01", null, "Gạo ST25 5kg", "túi", 180_000, 5, 20, false);

    /// <summary>Owes 100.000 of 400.000: 300.000 left.</summary>
    private static readonly PosCustomer Neighbour = new(9, "KH000009", "Cô Ba", "0901234567", 50, 400_000, 100_000);

    private static PosCart CartOnAccount(int bags = 1)
    {
        var cart = new PosCart();
        cart.Add(Rice, bags);
        cart.AttachCustomer(Neighbour);
        cart.SetOnAccount(true);
        return cart;
    }

    [Fact]
    public void Everything_goes_on_account_when_nothing_is_paid_now()
    {
        var cart = CartOnAccount();

        Assert.Equal(0m, cart.AmountPaid);
        Assert.Equal(180_000m, cart.OnAccountAmount);
        Assert.Equal(280_000m, cart.DebtAfterSale);
        Assert.Equal(0m, cart.AmountDue);
        var request = cart.BuildRequest().Value;
        Assert.Empty(request.Payments);
        Assert.Equal(180_000m, request.OnAccountAmount);
        Assert.Equal(9, request.CustomerId);
    }

    [Fact]
    public void A_part_payment_by_cash_or_transfer_leaves_the_rest_on_account()
    {
        var cart = CartOnAccount();
        cart.SetCashTendered(50_000);
        Assert.Equal(130_000m, cart.OnAccountAmount);
        Assert.Equal(new PaymentInput(PaymentMethod.Cash, 50_000), Assert.Single(cart.BuildRequest().Value.Payments));

        cart.SetPaymentMethod(PaymentMethod.BankTransfer);
        cart.SetPaymentReference("FT01");
        var request = cart.BuildRequest().Value;
        Assert.Equal(new PaymentInput(PaymentMethod.BankTransfer, 50_000, "FT01"), Assert.Single(request.Payments));
        Assert.Equal(130_000m, request.OnAccountAmount);
    }

    [Fact]
    public void Paying_the_whole_bill_after_all_is_an_ordinary_sale()
    {
        var cart = CartOnAccount();
        cart.SetCashTendered(200_000);

        Assert.Equal(0m, cart.OnAccountAmount);
        Assert.Equal(20_000m, cart.Change);
        Assert.Equal(0m, cart.BuildRequest().Value.OnAccountAmount);

        cart.SetPaymentMethod(PaymentMethod.Card); // a card is never charged more than the bill
        Assert.Equal(180_000m, cart.AmountPaid);
        Assert.Equal(0m, cart.Change);
    }

    [Fact]
    public void The_credit_limit_asks_for_a_minimum_prepayment()
    {
        var cart = CartOnAccount(bags: 2); // 360.000, only 300.000 left

        Assert.Equal(60_000m, cart.MinimumPrepayment);
        Assert.Equal("Vượt hạn mức ghi nợ – khách cần trả trước ít nhất 60.000 ₫.", cart.CheckoutBlocker);
        Assert.True(cart.BuildRequest().IsFailure);
        Assert.Equal([60_000m, 100_000m, 200_000m], cart.SuggestPrepayments());

        cart.SetCashTendered(60_000);
        Assert.Null(cart.CheckoutBlocker);
        Assert.Equal(400_000m, cart.DebtAfterSale);
    }

    [Fact]
    public void Turning_it_on_keeps_a_part_amount_but_drops_one_that_covers_the_bill()
    {
        var cart = new PosCart();
        cart.Add(Rice);
        cart.AttachCustomer(Neighbour);
        cart.SetCashTendered(100_000);
        cart.SetOnAccount(true);
        Assert.Equal(100_000m, cart.CashTendered);

        cart.SetOnAccount(false);
        Assert.Equal("Khách còn thiếu 80.000 ₫.", cart.CheckoutBlocker);

        cart.SetCashTendered(500_000);
        cart.SetOnAccount(true);
        Assert.Null(cart.CashTendered);
        Assert.Equal(180_000m, cart.OnAccountAmount);
    }

    [Fact]
    public void It_needs_a_customer_with_a_credit_limit()
    {
        var cart = new PosCart();
        cart.Add(Rice);
        Assert.Equal("sale.on_account", Assert.Throws<DomainException>(() => cart.SetOnAccount(true)).Code);

        cart.AttachCustomer(Neighbour with { CreditLimit = 0 });
        Assert.Equal("customer.credit", Assert.Throws<DomainException>(() => cart.SetOnAccount(true)).Code);
        Assert.False(cart.IsOnAccount);
    }

    [Fact]
    public void It_is_dropped_with_the_customer_but_survives_a_refresh_of_the_same_one()
    {
        var cart = CartOnAccount();
        cart.AttachCustomer(Neighbour with { DebtBalance = 0 });
        Assert.True(cart.IsOnAccount);
        cart.AttachCustomer(Neighbour with { CreditLimit = 0 });
        Assert.False(cart.IsOnAccount);

        cart = CartOnAccount();
        cart.AttachCustomer(Neighbour with { Id = 10 });
        Assert.False(cart.IsOnAccount);

        cart = CartOnAccount();
        cart.DetachCustomer();
        Assert.False(cart.IsOnAccount);
        Assert.Equal(180_000m, cart.AmountPaid);

        cart = CartOnAccount();
        cart.Clear();
        Assert.False(cart.IsOnAccount);
    }

    [Fact]
    public void The_customer_screen_shows_the_split_before_and_the_debt_after_paying()
    {
        var cart = CartOnAccount();
        Assert.Equal("Ghi nợ 180.000 ₫", CustomerDisplayState.FromCart(cart, "Tạp hóa").FooterText);
        cart.SetCashTendered(50_000);
        Assert.Equal("Trả trước 50.000 ₫ · Ghi nợ 130.000 ₫", CustomerDisplayState.FromCart(cart, "Tạp hóa").FooterText);

        var thanks = CustomerDisplayState.ThankYou("Tạp hóa", 180_000, 50_000, 0, null, 130_000, 230_000);
        Assert.Equal("Ghi nợ", thanks.AmountCaption);
        Assert.Equal(130_000m, thanks.Amount);
        Assert.Equal(["Tổng tiền", "Đã trả", "Ghi nợ", "Tổng nợ hiện tại"], thanks.Lines.Select(l => l.Name));
        Assert.Equal("230.000 ₫", thanks.Lines[^1].Amount);
    }
}
