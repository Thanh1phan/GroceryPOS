using GroceryPOS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Infrastructure.Tests;

public class SchemaTests
{
    [Fact]
    public void Sqlite_migrations_create_every_table()
    {
        using var db = new SqliteTestDatabase();
        using var context = db.CreateContext();

        Assert.Empty(context.Database.GetPendingMigrations());
        var tables = context.Database
            .SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_master WHERE type = 'table'")
            .ToList();
        foreach (var expected in new[] { "Users", "Roles", "RolePermissions", "AuditLogs", "Products", "Sales", "SaleLines",
                     "SalePayments", "SaleReturns", "StockMovements", "GoodsReceipts", "SupplierPayments", "SupplierReturns", "Shifts", "CashMovements" })
        {
            Assert.Contains(expected, tables);
        }
    }

    [Fact]
    public void Sqlite_model_matches_its_latest_migration() =>
        AssertNoPendingModelChanges(new SqliteDesignTimeFactory().CreateDbContext([]));

    [Fact]
    public void SqlServer_model_matches_its_latest_migration() =>
        AssertNoPendingModelChanges(new SqlServerDesignTimeFactory().CreateDbContext([]));

    [Fact]
    public void SqlServer_create_script_uses_native_types()
    {
        using var context = new SqlServerDesignTimeFactory().CreateDbContext([]);

        var script = context.Database.GenerateCreateScript();

        Assert.Contains("[SaleDate] datetimeoffset NOT NULL", script);
        Assert.Contains("[SellPrice] decimal(18,3) NOT NULL", script);
        Assert.Contains("[VatRate] decimal(5,2) NOT NULL", script);
        Assert.Contains("[Barcode] IS NOT NULL", script); // unique barcode allows many products without one
    }

    /// <summary>EF Core 8 equivalent of EF 9's HasPendingModelChanges: diff the snapshot against the current model.</summary>
    private static void AssertNoPendingModelChanges(DbContext context)
    {
        using (context)
        {
            var services = ((IInfrastructure<IServiceProvider>)context).Instance;
            var snapshot = services.GetRequiredService<IMigrationsAssembly>().ModelSnapshot;
            Assert.NotNull(snapshot);

            var snapshotModel = services.GetRequiredService<IModelRuntimeInitializer>().Initialize(snapshot.Model);
            var differences = services.GetRequiredService<IMigrationsModelDiffer>().GetDifferences(
                snapshotModel.GetRelationalModel(),
                services.GetRequiredService<IDesignTimeModel>().Model.GetRelationalModel());

            Assert.True(differences.Count == 0,
                "Model has changes not covered by a migration: " + string.Join(", ", differences.Select(d => d.GetType().Name)));
        }
    }

    [Fact]
    public async Task Shifts_closed_before_debt_refunds_existed_keep_their_frozen_totals_after_the_upgrade()
    {
        using var db = new SqliteTestDatabase();
        await using (var context = db.CreateContext())
        {
            var role = new Domain.Identity.Role("Thu ngân", isSystem: true);
            var cashier = new Domain.Identity.User("thungan", "Trần Thị Bình", "hash", role);
            context.AddRange(role, cashier);
            await context.SaveChangesAsync();

            var migrator = context.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
            var opened = new DateTimeOffset(2026, 12, 1, 7, 0, 0, TimeSpan.FromHours(7));
            var closed = new Domain.Shifts.Shift("CA261201-0001", cashier.Id, opened, 0);
            var totals = Domain.Shifts.ShiftTotals.Empty with { SalesCount = 2, SalesTotal = 90_000, CashSales = 90_000 };
            closed.Close(totals, 90_000, 0, null, opened.AddHours(8), cashier.Id, 5_000);
            context.Add(closed);
            context.Add(new Domain.Shifts.Shift("CA261202-0001", cashier.Id, opened.AddDays(1), 0));
            await context.SaveChangesAsync();

            // Back to the schema before the column existed, then upgrade like a store would.
            await migrator.MigrateAsync("AddCustomerCredit");
            await migrator.MigrateAsync();
        }

        await using var read = db.CreateContext();
        var shifts = await read.Set<Domain.Shifts.Shift>().OrderBy(s => s.Code).ToListAsync();
        Assert.Equal(90_000m, shifts[0].Totals!.NetRevenue);
        Assert.Equal(0m, shifts[0].Totals!.DebtRefunds);
        Assert.Null(shifts[1].Totals);
    }
}
