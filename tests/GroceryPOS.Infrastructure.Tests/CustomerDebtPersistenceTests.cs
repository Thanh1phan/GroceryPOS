using GroceryPOS.Application.Abstractions;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Partners;
using GroceryPOS.Domain.Sales;
using GroceryPOS.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GroceryPOS.Infrastructure.Tests;

/// <summary>Customer credit (bán ghi nợ) against real SQLite: new columns, the debt journal and phiếu thu queries.</summary>
public sealed class CustomerDebtPersistenceTests : IDisposable
{
    private static readonly DateTimeOffset Day1 = new(2026, 12, 13, 9, 0, 0, TimeSpan.FromHours(7));
    private readonly SqliteTestDatabase _db = new();

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Sale_on_account_journal_and_payments_round_trip_and_query_by_period()
    {
        int customerId, saleId, paymentId;
        await using (var context = _db.CreateContext())
        {
            var role = new Role(SystemRoles.Cashier, isSystem: true);
            var cashier = new User("thungan", "Trần Thị Bình", "hash", role);
            var category = new Category("Gạo");
            var customer = new Customer("KH001", "Cô Ba", "0901234567");
            customer.SetCreditLimit(1_000_000);
            context.AddRange(role, cashier, category, customer);
            await context.SaveChangesAsync();

            var rice = new Product("GAO01", "Gạo ST25 5kg", category.Id, "túi", 150_000, 180_000);
            rice.AdjustStock(10);
            context.Products.Add(rice);
            await context.SaveChangesAsync();

            var sale = new Sale("HD261213-0001", cashier.Id, Day1);
            sale.AddItem(rice, 2);
            sale.AttachCustomer(customer);
            sale.AddPayment(PaymentMethod.Cash, 60_000);
            sale.ChargeToAccount(300_000);
            sale.Complete(Day1, LoyaltyPolicy.Default);
            context.Sales.Add(sale);

            var journal = new CustomerDebtTransactionRepository(context);
            journal.Add(CustomerDebtTransaction.Charge(customer, 300_000, Day1, cashier.Id, sale.Code));
            var (payment, collected) = CustomerPayment.Collect("PT261213-0001", customer, 120_000, PaymentMethod.Cash, Day1.AddDays(1), cashier.Id, note: "Trả bớt");
            new CustomerPaymentRepository(context).Add(payment);
            journal.Add(collected);
            await context.SaveChangesAsync();
            (customerId, saleId, paymentId) = (customer.Id, sale.Id, payment.Id);
        }

        await using (var context = _db.CreateContext())
        {
            var customer = await context.Customers.SingleAsync(c => c.Id == customerId);
            Assert.Equal(1_000_000m, customer.CreditLimit);
            Assert.Equal(180_000m, customer.DebtBalance);

            var sale = await context.Sales.SingleAsync(s => s.Id == saleId);
            Assert.Equal(300_000m, sale.OnAccountAmount);
            Assert.Equal(300_000m, sale.OnAccountOutstanding);

            var payments = new CustomerPaymentRepository(context);
            Assert.Equal("PT261213-0001", await payments.GetLastCodeWithPrefixAsync("PT261213-"));
            var found = Assert.Single(await payments.SearchAsync(new CustomerDebtFilter(Day1.AddHours(12), Day1.AddDays(2), customerId)));
            Assert.Equal(paymentId, found.Id);
            Assert.Equal(300_000m, found.DebtBefore);
            Assert.Empty(await payments.SearchAsync(new CustomerDebtFilter(Day1, Day1.AddHours(12))));

            var journal = new CustomerDebtTransactionRepository(context);
            var dayTwo = Assert.Single(await journal.ListAsync(customerId, new CustomerDebtFilter(Day1.AddHours(12), null)));
            Assert.Equal(CustomerDebtKind.Payment, dayTwo.Kind);
            Assert.Equal(-120_000m, dayTwo.Amount);
            Assert.Equal(180_000m, dayTwo.BalanceAfter);
            Assert.Equal(300_000m, (await journal.GetLastBeforeAsync(customerId, Day1.AddHours(12)))!.BalanceAfter);
            Assert.Null(await journal.GetLastBeforeAsync(customerId, Day1));
            Assert.Equal(Day1.AddDays(1), (await journal.GetLastActivityAsync(new[] { customerId, 999 }))[customerId]);
        }
    }
}
