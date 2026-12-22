using GroceryPOS.Domain.Catalog;
using GroceryPOS.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GroceryPOS.Infrastructure.Tests;

public sealed class ProductUnitPersistenceTests : IDisposable
{
    private readonly SqliteTestDatabase _db = new();

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Units_round_trip_are_found_by_barcode_and_can_swap_barcodes()
    {
        await using (var context = _db.CreateContext())
        {
            var category = new Category("Bia");
            context.Add(category);
            await context.SaveChangesAsync();
            var beer = new Product("BIA01", "Bia Tiger", category.Id, "lon", 12_500, 15_000);
            beer.SetUnits([new("lốc", 6, 88_000, "PACK"), new("thùng", 24, 340_000, "CASE")]);
            context.Add(beer);
            await context.SaveChangesAsync();
        }

        await using (var context = _db.CreateContext())
        {
            var products = new ProductRepository(context);
            var beer = await products.GetByBarcodeAsync("CASE");
            Assert.NotNull(beer);
            Assert.Equal(340_000m, beer.FindUnit("thùng")!.SellPrice);
            Assert.Equal("BIA01", Assert.Single(await products.SearchAsync("PACK", 5)).Code);

            // Scanned into the wrong rows: swapping must not trip over the unique index.
            beer.SetUnits([new("lốc", 6, 88_000, "CASE"), new("thùng", 24, 340_000, "PACK")]);
            await context.SaveChangesAsync();
        }

        await using (var context = _db.CreateContext())
        {
            var beer = await context.Products.SingleAsync();
            Assert.Equal(["CASE", "PACK"], beer.Units.OrderBy(u => u.Factor).Select(u => u.Barcode));
            beer.SetUnits([]);
            await context.SaveChangesAsync();
            Assert.Equal(0, await context.Set<ProductUnit>().CountAsync());
        }
    }

    [Fact]
    public async Task A_goods_receipt_line_by_the_case_keeps_its_unit_and_factor()
    {
        await using (var context = _db.CreateContext())
        {
            var category = new Category("Bia");
            context.Add(category);
            var supplier = new Domain.Partners.Supplier("NCC01", "NPP bia");
            context.Add(supplier);
            await context.SaveChangesAsync();
            var beer = new Product("BIA01", "Bia Tiger", category.Id, "lon", 10_000, 15_000);
            beer.SetUnits([new("thùng", 24, 340_000, "CASE")]);
            context.Add(beer);
            await context.SaveChangesAsync();
            var user = new Domain.Identity.User(
                "thukho", "Lê Văn C", "hash", new Domain.Identity.Role(Domain.Identity.SystemRoles.Storekeeper, isSystem: true));
            context.Add(user);
            await context.SaveChangesAsync();
            var receipt = new Domain.Purchasing.GoodsReceipt("PN1", supplier.Id, user.Id, DateTimeOffset.UtcNow);
            receipt.AddLine(beer, 2, 252_000, unit: "thùng");
            context.Add(receipt);
            await context.SaveChangesAsync();
        }

        await using (var context = _db.CreateContext())
        {
            var line = await context.Set<Domain.Purchasing.GoodsReceiptLine>().SingleAsync();
            Assert.Equal(("thùng", 24, "lon"), (line.Unit, line.UnitFactor, line.BaseUnit));
            Assert.Equal(48m, line.BaseQuantity);
            Assert.Equal(10_500m, line.EffectiveBaseUnitCost);
        }
    }

    [Fact]
    public async Task A_supplier_return_by_the_case_keeps_its_unit_and_factor()
    {
        await using (var context = _db.CreateContext())
        {
            var category = new Category("Bia");
            context.Add(category);
            var supplier = new Domain.Partners.Supplier("NCC01", "NPP bia");
            context.Add(supplier);
            await context.SaveChangesAsync();
            var beer = new Product("BIA01", "Bia Tiger", category.Id, "lon", 10_000, 15_000);
            beer.SetUnits([new("thùng", 24, 340_000, "CASE")]);
            context.Add(beer);
            await context.SaveChangesAsync();
            var user = new Domain.Identity.User(
                "thukho", "Lê Văn C", "hash", new Domain.Identity.Role(Domain.Identity.SystemRoles.Storekeeper, isSystem: true));
            context.Add(user);
            await context.SaveChangesAsync();
            var receipt = new Domain.Purchasing.GoodsReceipt("PN1", supplier.Id, user.Id, DateTimeOffset.UtcNow);
            receipt.AddLine(beer, 2, 252_000, unit: "thùng");
            var products = new Dictionary<int, Product> { [beer.Id] = beer };
            receipt.Complete(products, DateTimeOffset.UtcNow, user.Id);
            supplier.AddDebt(receipt.DebtAmount);
            context.Add(receipt);
            await context.SaveChangesAsync();
            var posting = Domain.Purchasing.SupplierReturn.Create(
                "TN1", supplier, receipt, new Dictionary<int, decimal>(), [new Domain.Purchasing.SupplierReturnItem(beer.Id, 1, Unit: "thùng")],
                products, 0, null, "Hàng móp", null, DateTimeOffset.UtcNow, user.Id);
            context.Add(posting.Return);
            await context.SaveChangesAsync();
        }

        await using (var context = _db.CreateContext())
        {
            var line = await context.Set<Domain.Purchasing.SupplierReturnLine>().SingleAsync();
            Assert.Equal(("thùng", 24, "lon"), (line.Unit, line.UnitFactor, line.BaseUnit));
            Assert.Equal((1m, 24m, 252_000m), (line.Quantity, line.BaseQuantity, line.UnitPrice));
        }
    }
}
