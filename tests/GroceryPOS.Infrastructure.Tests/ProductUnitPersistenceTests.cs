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
}
