using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Partners;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Domain.Tests;

public class CustomerCreditTests
{
    private static Customer WithLimit(decimal limit)
    {
        var customer = TestData.Customer();
        customer.SetCreditLimit(limit);
        return customer;
    }

    [Fact]
    public void Credit_limit_is_a_whole_non_negative_amount_and_zero_means_no_credit()
    {
        var customer = TestData.Customer();
        Assert.False(customer.AllowsCredit);
        Assert.Equal(0m, customer.AvailableCredit);

        Assert.Throws<DomainException>(() => customer.SetCreditLimit(-1));
        Assert.Throws<DomainException>(() => customer.SetCreditLimit(1_000.5m));

        customer.SetCreditLimit(500_000);
        Assert.True(customer.AllowsCredit);
        Assert.Equal(500_000m, customer.AvailableCredit);
    }

    [Fact]
    public void Charge_journals_the_change_and_respects_the_limit()
    {
        var customer = WithLimit(300_000);

        var first = CustomerDebtTransaction.Charge(customer, 200_000, TestData.Now, 3, "HD261008-0001");

        Assert.Equal(CustomerDebtKind.Sale, first.Kind);
        Assert.Equal(200_000m, first.Amount);
        Assert.Equal(0m, first.BalanceBefore);
        Assert.Equal(200_000m, first.BalanceAfter);
        Assert.Equal(200_000m, customer.DebtBalance);
        Assert.Equal(100_000m, customer.AvailableCredit);

        var over = Assert.Throws<DomainException>(() => CustomerDebtTransaction.Charge(customer, 100_001, TestData.Now, 3, "HD2"));
        Assert.Equal("customer.credit_limit", over.Code);
        Assert.Contains("chỉ được ghi nợ thêm 100.000 ₫", over.Message);
        Assert.Equal(200_000m, customer.DebtBalance);

        CustomerDebtTransaction.Charge(customer, 100_000, TestData.Now, 3, "HD3");
        Assert.Equal(0m, customer.AvailableCredit);
    }

    [Fact]
    public void Charge_is_refused_without_a_limit_for_inactive_customers_and_for_fractional_amounts()
    {
        var noCredit = TestData.Customer();
        Assert.Contains("chưa được phép mua ghi nợ", Assert.Throws<DomainException>(
            () => CustomerDebtTransaction.Charge(noCredit, 10_000, TestData.Now, 3, "HD1")).Message);

        var inactive = WithLimit(100_000);
        inactive.Deactivate();
        Assert.Throws<DomainException>(() => CustomerDebtTransaction.Charge(inactive, 10_000, TestData.Now, 3, "HD1"));

        var customer = WithLimit(100_000);
        Assert.Throws<DomainException>(() => CustomerDebtTransaction.Charge(customer, 0, TestData.Now, 3, "HD1"));
        Assert.Throws<DomainException>(() => CustomerDebtTransaction.Charge(customer, 10.5m, TestData.Now, 3, "HD1"));
        Assert.Equal(0m, customer.DebtBalance);
    }

    [Fact]
    public void Reverse_never_takes_the_debt_below_zero()
    {
        var customer = WithLimit(500_000);
        CustomerDebtTransaction.Charge(customer, 80_000, TestData.Now, 3, "HD1");

        var reversed = CustomerDebtTransaction.Reverse(customer, CustomerDebtKind.SaleVoid, 120_000, TestData.Now, 3, "HD1");

        Assert.NotNull(reversed);
        Assert.Equal(-80_000m, reversed.Amount);
        Assert.Equal(0m, customer.DebtBalance);
        Assert.Null(CustomerDebtTransaction.Reverse(customer, CustomerDebtKind.SaleReturn, 10_000, TestData.Now, 3, "TH1"));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => CustomerDebtTransaction.Reverse(customer, CustomerDebtKind.Payment, 1, TestData.Now, 3, "X"));
    }

    [Fact]
    public void Adjust_records_old_debt_beyond_the_limit_but_needs_a_reason_and_cannot_go_negative()
    {
        var customer = TestData.Customer(); // no credit limit: old notebook debt is still recorded

        var opening = CustomerDebtTransaction.Adjust(customer, 350_000, TestData.Now, 3, " Nợ cũ sổ tay ");

        Assert.Equal(CustomerDebtKind.Adjustment, opening.Kind);
        Assert.Equal("Nợ cũ sổ tay", opening.Note);
        Assert.Equal(350_000m, customer.DebtBalance);

        Assert.Throws<DomainException>(() => CustomerDebtTransaction.Adjust(customer, 10_000, TestData.Now, 3, " "));
        Assert.Throws<DomainException>(() => CustomerDebtTransaction.Adjust(customer, 0, TestData.Now, 3, "x"));
        Assert.Throws<DomainException>(() => CustomerDebtTransaction.Adjust(customer, -350_001, TestData.Now, 3, "x"));

        CustomerDebtTransaction.Adjust(customer, -50_000, TestData.Now, 3, "Ghi nhầm");
        Assert.Equal(300_000m, customer.DebtBalance);
    }

    [Fact]
    public void Collect_and_cancel_a_payment_move_the_debt_both_ways()
    {
        var customer = WithLimit(500_000);
        CustomerDebtTransaction.Charge(customer, 150_000, TestData.Now, 3, "HD1");

        var (payment, collected) = CustomerPayment.Collect("pt261008-0001", customer, 100_000, PaymentMethod.Cash, TestData.Now, 3, shiftId: 9, note: " Trả bớt ");

        Assert.Equal("PT261008-0001", payment.Code);
        Assert.Equal(150_000m, payment.DebtBefore);
        Assert.Equal(50_000m, payment.DebtAfter);
        Assert.Equal(9, payment.ShiftId);
        Assert.Equal(CustomerDebtKind.Payment, collected.Kind);
        Assert.Equal(-100_000m, collected.Amount);
        Assert.Equal("Trả bớt", collected.Note);

        Assert.Throws<DomainException>(() => payment.Cancel(customer, TestData.Now, 3, ""));
        var cancelled = payment.Cancel(customer, TestData.Now.AddHours(1), 3, "Thu nhầm khách");
        Assert.Equal(CustomerDebtKind.PaymentCancelled, cancelled.Kind);
        Assert.Equal(150_000m, customer.DebtBalance);
        Assert.True(payment.IsCancelled);
        Assert.Throws<DomainException>(() => payment.Cancel(customer, TestData.Now.AddHours(2), 3, "Lần nữa"));
    }

    [Fact]
    public void Collect_rejects_card_amounts_above_the_debt_and_customers_without_debt()
    {
        var customer = WithLimit(500_000);
        Assert.Equal("customer_payment.no_debt", Assert.Throws<DomainException>(
            () => CustomerPayment.Collect("PT1", customer, 1_000, PaymentMethod.Cash, TestData.Now, 3)).Code);

        CustomerDebtTransaction.Charge(customer, 50_000, TestData.Now, 3, "HD1");
        Assert.Equal("customer_payment.method", Assert.Throws<DomainException>(
            () => CustomerPayment.Collect("PT1", customer, 1_000, PaymentMethod.Card, TestData.Now, 3)).Code);
        Assert.Contains("vượt quá công nợ", Assert.Throws<DomainException>(
            () => CustomerPayment.Collect("PT1", customer, 50_001, PaymentMethod.Cash, TestData.Now, 3)).Message);
        Assert.Equal(50_000m, customer.DebtBalance);
    }
}

public class SaleOnAccountTests
{
    private static Sale DraftFor(Customer? customer, params (int Id, decimal Price, decimal Qty)[] items)
    {
        var sale = new Sale("HD261008-0001", 3, TestData.Now);
        foreach (var (id, price, qty) in items)
        {
            sale.AddItem(TestData.Product(id, price), qty);
        }

        if (customer is not null)
        {
            sale.AttachCustomer(customer);
        }

        return sale;
    }

    [Fact]
    public void Sale_can_be_settled_partly_or_fully_on_account()
    {
        var sale = DraftFor(TestData.Customer(), (1, 50_000, 2));
        sale.AddPayment(PaymentMethod.Cash, 30_000);
        sale.ChargeToAccount(70_000);

        Assert.Equal(0m, sale.AmountDue);
        Assert.Equal(0m, sale.ChangeDue);
        sale.Complete(TestData.Now, LoyaltyPolicy.Default);

        Assert.True(sale.IsOnAccount);
        Assert.Equal(70_000m, sale.OnAccountOutstanding);

        var whole = DraftFor(TestData.Customer(), (1, 50_000, 1));
        whole.ChargeToAccount(50_000);
        whole.Complete(TestData.Now, LoyaltyPolicy.Default);
        Assert.Empty(whole.Payments);
    }

    [Fact]
    public void On_account_needs_a_customer_and_must_settle_the_total_exactly()
    {
        var anonymous = DraftFor(null, (1, 50_000, 1));
        Assert.Throws<DomainException>(() => anonymous.ChargeToAccount(10_000));

        var short_ = DraftFor(TestData.Customer(), (1, 50_000, 1));
        short_.ChargeToAccount(20_000);
        Assert.Equal(30_000m, short_.AmountDue);
        Assert.Equal("sale.unpaid", Assert.Throws<DomainException>(() => short_.Complete(TestData.Now, LoyaltyPolicy.Default)).Code);

        var withChange = DraftFor(TestData.Customer(), (1, 50_000, 1));
        withChange.AddPayment(PaymentMethod.Cash, 50_000);
        withChange.ChargeToAccount(10_000);
        Assert.Contains("không trả tiền thừa", Assert.Throws<DomainException>(() => withChange.Complete(TestData.Now, LoyaltyPolicy.Default)).Message);

        var tooMuch = DraftFor(TestData.Customer(), (1, 50_000, 1));
        tooMuch.ChargeToAccount(60_000);
        Assert.Throws<DomainException>(() => tooMuch.Complete(TestData.Now, LoyaltyPolicy.Default));

        Assert.Throws<DomainException>(() => tooMuch.ChargeToAccount(-1));
        Assert.Throws<DomainException>(() => tooMuch.ChargeToAccount(0.5m));
    }

    [Fact]
    public void Changing_or_removing_the_customer_clears_the_on_account_amount()
    {
        var sale = DraftFor(TestData.Customer(1), (1, 50_000, 1));
        sale.ChargeToAccount(50_000);

        sale.AttachCustomer(TestData.Customer(2));
        Assert.Equal(0m, sale.OnAccountAmount);

        sale.ChargeToAccount(50_000);
        sale.DetachCustomer();
        Assert.Equal(0m, sale.OnAccountAmount);
    }

    [Fact]
    public void Return_refund_is_set_against_the_invoice_debt_first()
    {
        var sale = DraftFor(TestData.Customer(), (1, 30_000, 2), (2, 10_000, 4)).WithId(5);
        sale.AddPayment(PaymentMethod.Cash, 40_000);
        sale.ChargeToAccount(60_000);
        sale.Complete(TestData.Now, LoyaltyPolicy.Default);
        var milk = sale.Lines[0];
        var snack = sale.Lines[1];

        var first = SaleReturn.Create("TH1", sale, 3, TestData.Now, "Hỏng", PaymentMethod.Cash, new[] { new ReturnItem(milk, 2) }, maxDebtOffset: 1_000_000);
        Assert.Equal(60_000m, first.RefundTotal);
        Assert.Equal(60_000m, first.DebtOffset);
        Assert.Equal(0m, first.MoneyRefunded);
        Assert.Equal(0m, sale.OnAccountOutstanding);

        // The invoice's debt is used up, so the next return is paid out in money.
        var second = SaleReturn.Create("TH2", sale, 3, TestData.Now, "Hỏng", PaymentMethod.Cash, new[] { new ReturnItem(snack, 1) }, maxDebtOffset: 1_000_000);
        Assert.Equal(0m, second.DebtOffset);
        Assert.Equal(10_000m, second.MoneyRefunded);
    }

    [Fact]
    public void Return_offset_is_capped_by_the_customer_debt_passed_in()
    {
        var sale = DraftFor(TestData.Customer(), (1, 30_000, 2)).WithId(5);
        sale.ChargeToAccount(60_000);
        sale.Complete(TestData.Now, LoyaltyPolicy.Default);

        // The customer already paid 50.000 of it: only 10.000 is still owed.
        var ret = SaleReturn.Create("TH1", sale, 3, TestData.Now, "Hỏng", PaymentMethod.Cash, new[] { new ReturnItem(sale.Lines[0], 1) }, maxDebtOffset: 10_000);

        Assert.Equal(30_000m, ret.RefundTotal);
        Assert.Equal(10_000m, ret.DebtOffset);
        Assert.Equal(20_000m, ret.MoneyRefunded);
        Assert.Equal(50_000m, sale.OnAccountOutstanding);
    }
}
