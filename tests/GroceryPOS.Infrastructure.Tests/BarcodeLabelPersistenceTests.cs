using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Catalog.Labels;
using GroceryPOS.Application.Sales;
using GroceryPOS.Domain.Auditing;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Infrastructure.Auditing;
using GroceryPOS.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GroceryPOS.Infrastructure.Tests;

public sealed class BarcodeLabelPersistenceTests : IDisposable
{
    private readonly SqliteTestDatabase _db = new();

    public void Dispose() => _db.Dispose();

    private async Task<(int Rice, int Cake, int Beer)> SeedAsync()
    {
        await using var context = _db.CreateContext();
        var category = new Category("Tạp hóa");
        context.Add(category);
        await context.SaveChangesAsync();
        var rice = new Product("GAO01", "Gạo ST25", category.Id, "kg", 25_000, 32_000);
        var cake = new Product("BANH01", "Bánh bò", category.Id, "cái", 3_000, 5_000);
        var beer = new Product("BIA01", "Bia Tiger", category.Id, "lon", 12_500, 15_000);
        beer.SetBarcode("8934673123457");
        beer.SetUnits([new ProductUnitSpec("thùng", 24, 340_000, InStoreBarcode.Create(4))]);
        context.AddRange(rice, cake, beer);
        await context.SaveChangesAsync();
        return (rice.Id, cake.Id, beer.Id);
    }

    [Fact]
    public async Task Repository_lists_product_and_pack_barcodes_with_the_prefix_only()
    {
        await SeedAsync();
        await using var context = _db.CreateContext();

        var codes = await new ProductRepository(context).ListBarcodesStartingWithAsync(InStoreBarcode.Prefix);

        Assert.Equal([InStoreBarcode.Create(4)], codes);
    }

    [Fact]
    public async Task Assigned_codes_are_saved_audited_scannable_at_the_till_and_continue_the_sequence()
    {
        var (rice, cake, beer) = await SeedAsync();
        _db.CurrentUser.Session = new UserSession(1, "quanly", "Quản lý", SystemRoles.Manager,
            new HashSet<string> { Permissions.ProductsView, Permissions.ProductsManage }, _db.Clock.Now);

        await using (var context = _db.CreateContext())
        {
            var service = new BarcodeLabelService(new ProductRepository(context), context, _db.CurrentUser, new AuditService(context, _db.Clock, _db.CurrentUser));
            var result = await service.AssignInStoreBarcodesAsync([cake, beer, rice]);
            Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
            Assert.Equal([InStoreBarcode.Create(5), InStoreBarcode.Create(6)], result.Value.Select(a => a.Barcode));
        }

        await using (var context = _db.CreateContext())
        {
            var products = await context.Products.AsNoTracking().OrderBy(p => p.Id).ToListAsync();
            Assert.Equal([InStoreBarcode.Create(6), InStoreBarcode.Create(5), "8934673123457"], products.Select(p => p.Barcode));
            Assert.Equal(2, await context.AuditLogs.CountAsync(a => a.Action == AuditActions.ProductUpdated));

            var scanned = await new PosLookupService(new ProductRepository(context), new CustomerRepository(context)).FindForScanAsync(InStoreBarcode.Create(5));
            Assert.Equal(cake, scanned.Value.Id);

            var service = new BarcodeLabelService(new ProductRepository(context), context, _db.CurrentUser, new AuditService(context, _db.Clock, _db.CurrentUser));
            Assert.Equal(InStoreBarcode.Create(7), (await service.SuggestInStoreBarcodeAsync()).Value);
            Assert.Empty((await service.ListWithoutBarcodeAsync()).Value);
        }
    }
}
