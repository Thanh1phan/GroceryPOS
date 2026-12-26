using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Partners;
using GroceryPOS.Domain.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GroceryPOS.Infrastructure.Tests;

/// <summary>Customer returns counted in base units on the invoice line (single cans from a case).</summary>
public sealed class SaleReturnBaseUnitPersistenceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 9, 0, 0, TimeSpan.FromHours(7));
    private readonly SqliteTestDatabase _db = new();

    public void Dispose() => _db.Dispose();

    /// <summary>A completed invoice: 2 thùng Tiger (24 lon) and 3 lon sold singly.</summary>
    private async Task<int> SeedSaleAsync(Func<Sale, SaleLine, SaleReturn?>? returnOf = null)
    {
        await using var context = _db.CreateContext();
        var role = new Role("Thu ngân", isSystem: true);
        var cashier = new User("thungan", "Trần Thị Bình", "hash", role);
        var category = new Category("Bia");
        context.AddRange(role, cashier, category);
        await context.SaveChangesAsync();
        var beer = new Product("BIA01", "Bia Tiger", category.Id, "lon", 12_500, 15_000);
        beer.SetUnits([new("thùng", 24, 340_000, "CASE")]);
        context.Add(beer);
        await context.SaveChangesAsync();

        var sale = new Sale("HD261220-0001", cashier.Id, Now);
        var caseLine = sale.AddItem(beer, 2, beer.FindUnit("thùng"));
        sale.AddItem(beer, 3);
        sale.AddPayment(PaymentMethod.Cash, 800_000);
        sale.Complete(Now, LoyaltyPolicy.Default);
        context.Add(sale);
        await context.SaveChangesAsync();
        if (returnOf?.Invoke(sale, caseLine) is { } saleReturn)
        {
            context.Add(saleReturn);
            await context.SaveChangesAsync();
        }

        return sale.Id;
    }

    [Fact]
    public async Task Cans_returned_from_a_case_round_trip_on_the_line_and_the_return()
    {
        var saleId = await SeedSaleAsync((sale, line) => SaleReturn.Create(
            "TH261220-0001", sale, sale.CashierId, Now, "Lon móp", PaymentMethod.Cash, [new ReturnItem(line, 5, BaseUnit: "lon")]));

        await using var context = _db.CreateContext();
        var sale = await context.Set<Sale>().SingleAsync(s => s.Id == saleId);
        var caseLine = sale.Lines.Single(l => l.UnitFactor == 24);
        Assert.Equal((5m, 43m), (caseLine.ReturnedBaseQuantity, caseLine.RemainingBaseQuantity));
        Assert.Equal(70_833m, caseLine.RefundedAmount);
        var returned = Assert.Single((await context.Set<SaleReturn>().SingleAsync()).Lines);
        Assert.Equal(("lon", 1, 5m, 12_500m), (returned.Unit, returned.UnitFactor, returned.Quantity, returned.UnitCost));
    }

    [Fact]
    public async Task Returns_counted_in_cases_before_the_upgrade_are_counted_in_cans_after_it()
    {
        var saleId = await SeedSaleAsync();
        await using (var context = _db.CreateContext())
        {
            var migrator = context.GetService<IMigrator>();
            await migrator.MigrateAsync("AddSupplierReturnUnits");

            // Old schema: the quantity returned in the unit sold – one can typed as 0,042 thùng, 2 of the single cans.
            await context.Database.ExecuteSqlRawAsync("UPDATE SaleLines SET ReturnedQuantity = '0.042' WHERE UnitFactor = 24");
            await context.Database.ExecuteSqlRawAsync("UPDATE SaleLines SET ReturnedQuantity = '2.0' WHERE UnitFactor = 1");
            await migrator.MigrateAsync();
        }

        await using (var context = _db.CreateContext())
        {
            var sale = await context.Set<Sale>().SingleAsync(s => s.Id == saleId);
            var caseLine = sale.Lines.Single(l => l.UnitFactor == 24);
            var singles = sale.Lines.Single(l => l.UnitFactor == 1);
            Assert.Equal((1m, 47m), (caseLine.ReturnedBaseQuantity, caseLine.RemainingBaseQuantity));
            Assert.Equal((2m, 1m), (singles.ReturnedBaseQuantity, singles.RemainingBaseQuantity));
        }

        await using (var context = _db.CreateContext())
        {
            // And back down: the old column holds the quantity in the unit sold again.
            await context.GetService<IMigrator>().MigrateAsync("AddSupplierReturnUnits");
            var values = await context.Database
                .SqlQueryRaw<string>("SELECT CAST(ReturnedQuantity AS TEXT) AS Value FROM SaleLines ORDER BY UnitFactor")
                .ToListAsync();
            Assert.Equal([2m, 0.042m], values.Select(v => decimal.Parse(v, System.Globalization.CultureInfo.InvariantCulture)));
            await context.GetService<IMigrator>().MigrateAsync();
        }
    }
}
