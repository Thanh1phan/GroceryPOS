using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Promotions;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Promotions;
using GroceryPOS.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GroceryPOS.Infrastructure.Tests;

public sealed class PromotionPersistenceTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 12, 28);
    private readonly SqliteTestDatabase _db = new();

    public PromotionPersistenceTests()
    {
        _db.Clock.Now = new DateTimeOffset(2026, 12, 28, 3, 0, 0, TimeSpan.Zero);
    }

    public void Dispose() => _db.Dispose();

    private async Task<(int Beer, int Noodles)> SeedProductsAsync()
    {
        await using var context = _db.CreateContext();
        var category = new Category("Tạp hóa");
        context.Add(category);
        await context.SaveChangesAsync();
        var beer = new Product("BIA01", "Bia Tiger", category.Id, "lon", 12_500, 15_000);
        var noodles = new Product("MI01", "Mì Hảo Hảo", category.Id, "gói", 3_200, 4_000);
        context.AddRange(beer, noodles);
        await context.SaveChangesAsync();
        return (beer.Id, noodles.Id);
    }

    [Fact]
    public async Task A_promotion_round_trips_with_its_schedule_and_items()
    {
        var (beer, noodles) = await SeedProductsAsync();
        var schedule = PromotionSchedule.Create(Today, Today.AddDays(13), PromotionDays.Saturday | PromotionDays.Sunday,
            new TimeOnly(17, 0), new TimeOnly(19, 30));
        await using (var context = _db.CreateContext())
        {
            context.Add(new Promotion("KM0001", "Giờ vàng", PromotionType.ComboPrice, schedule,
                [PromotionItemSpec.ComboPart(beer, 2), PromotionItemSpec.ComboPart(noodles, 1)], 30_000, "Cuối tuần"));
            await context.SaveChangesAsync();
        }

        await using (var context = _db.CreateContext())
        {
            var promotion = await context.Promotions.SingleAsync();
            Assert.Equal(schedule, promotion.Schedule);
            Assert.Equal(30_000m, promotion.ComboPrice);
            Assert.Equal([(beer, 2), (noodles, 1)], promotion.Items.OrderBy(i => i.Id).Select(i => (i.ProductId, i.Quantity)));
            Assert.Equal(_db.Clock.Now, promotion.CreatedAt);

            promotion.Update("Giờ vàng", schedule, [PromotionItemSpec.ComboPart(beer, 3)], 40_000);
            promotion.Stop(_db.Clock.Now, TimeSpan.FromHours(7), "quanly");
            await context.SaveChangesAsync();
        }

        await using var read = _db.CreateContext();
        var stored = await read.Promotions.SingleAsync();
        Assert.Equal((beer, 3), (stored.Items.Single().ProductId, stored.Items.Single().Quantity));
        Assert.Equal(1, await read.Set<PromotionItem>().CountAsync()); // replaced items are deleted, not orphaned
        Assert.Equal(_db.Clock.Now, stored.StoppedAt);
    }

    [Fact]
    public async Task Repository_lists_promotions_running_on_a_date_and_every_code()
    {
        var (beer, _) = await SeedProductsAsync();
        await using (var context = _db.CreateContext())
        {
            Promotion Make(string code, int fromDay, int toDay) => new(code, code, PromotionType.SpecialPrice,
                PromotionSchedule.Create(Today.AddDays(fromDay), Today.AddDays(toDay)), [PromotionItemSpec.Discounted(beer, 14_000)]);

            var stopped = Make("KM0004", -1, 1);
            stopped.Stop(_db.Clock.Now, TimeSpan.FromHours(7), null);
            context.AddRange(Make("KM0001", 0, 0), Make("KM0002", -5, -1), Make("KM0003", 1, 3), stopped, Make("KM0005", -30, 30));
            await context.SaveChangesAsync();
        }

        await using var read = _db.CreateContext();
        var repository = new PromotionRepository(read);
        Assert.Equal(["KM0001", "KM0005"], (await repository.ListOnDateAsync(Today)).Select(p => p.Code));
        Assert.Equal(["KM0003", "KM0005"], (await repository.ListOnDateAsync(Today.AddDays(2))).Select(p => p.Code));
        Assert.Equal(5, (await repository.ListCodesAsync()).Count);
    }

    [Fact]
    public async Task Service_on_the_real_database_creates_stops_and_feeds_the_till()
    {
        var (beer, _) = await SeedProductsAsync();
        _db.CurrentUser.Session = new UserSession(1, "quanly", "Quản lý", SystemRoles.Manager,
            new HashSet<string> { Permissions.ProductsView, Permissions.PromotionsManage, Permissions.SalesCreate }, _db.Clock.Now);

        int id;
        await using (var context = _db.CreateContext())
        {
            var service = new PromotionService(new PromotionRepository(context), new ProductRepository(context), context,
                _db.CurrentUser, new NoAudit(), _db.Clock);
            var created = await service.CreateAsync(new SavePromotionRequest("Bia giá sốc", PromotionType.SpecialPrice, Today, Today.AddDays(2),
                [new PromotionItemInput(beer, PromotionItemRole.Discounted, 1, 13_500)]));
            Assert.True(created.IsSuccess, created.IsFailure ? created.Error.Message : null);
            id = created.Value.Id;
            Assert.Single((await service.ListForTodayAsync()).Value);
        }

        await using (var context = _db.CreateContext())
        {
            var service = new PromotionService(new PromotionRepository(context), new ProductRepository(context), context,
                _db.CurrentUser, new NoAudit(), _db.Clock);
            Assert.True((await service.StopAsync(id)).IsSuccess);
            Assert.Empty((await service.ListForTodayAsync()).Value);
            Assert.Equal("Đã dừng", (await service.ListAsync()).Value.Single().StatusName);
        }
    }

    [Fact]
    public async Task Upgrading_an_older_database_gives_the_built_in_manager_role_the_new_permission_only()
    {
        await using (var context = _db.CreateContext())
        {
            var manager = new Role(SystemRoles.Manager, isSystem: true);
            manager.Grant(Permissions.ProductsView);
            var custom = new Role("Ca đêm", isSystem: false);
            custom.Grant(Permissions.SalesCreate);
            context.AddRange(manager, custom);
            await context.SaveChangesAsync();

            var migrator = context.GetService<IMigrator>();
            await migrator.MigrateAsync("TrackSaleReturnsInBaseUnits");
            await migrator.MigrateAsync();
        }

        await using var read = _db.CreateContext();
        var roles = await read.Roles.ToDictionaryAsync(r => r.Name);
        Assert.True(roles[SystemRoles.Manager].HasPermission(Permissions.PromotionsManage));
        Assert.True(roles[SystemRoles.Manager].HasPermission(Permissions.ProductsView));
        Assert.False(roles["Ca đêm"].HasPermission(Permissions.PromotionsManage));
    }

    private sealed class NoAudit : IAuditService
    {
        public void Record(string action, string? entityName = null, string? entityId = null, string? details = null)
        {
        }

        public void RecordFor(int? userId, string? username, string action, string? details = null)
        {
        }
    }
}
