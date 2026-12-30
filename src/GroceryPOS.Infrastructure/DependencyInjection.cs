using GroceryPOS.Application.Abstractions;
using GroceryPOS.Infrastructure.Auditing;
using GroceryPOS.Infrastructure.Backup;
using GroceryPOS.Infrastructure.Catalog;
using GroceryPOS.Infrastructure.Reports;
using GroceryPOS.Infrastructure.Sales;
using GroceryPOS.Infrastructure.Logging;
using GroceryPOS.Infrastructure.Persistence;
using GroceryPOS.Infrastructure.Persistence.Repositories;
using GroceryPOS.Infrastructure.Persistence.Seeding;
using GroceryPOS.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Serilog.Extensions.Logging;

namespace GroceryPOS.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Registers everything the application layer needs from Infrastructure: the database (<see cref="AddPersistence"/>),
    /// repositories, audit log, BCrypt password hashing and the start-up <see cref="IDatabaseInitializer"/>.
    /// All database-bound services are scoped, so one scope = one unit of work. Parked carts go to a per-machine
    /// JSON file (<see cref="ParkedOrderOptions"/>).
    /// </summary>
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services, DatabaseOptions database, SeedOptions? seed = null, ParkedOrderOptions? parkedOrders = null)
    {
        var parkedPath = (parkedOrders ?? new ParkedOrderOptions()).ResolveFilePath();
        services.TryAddSingleton<IParkedOrderStore>(sp =>
            new JsonFileParkedOrderStore(parkedPath, sp.GetService<ILogger<JsonFileParkedOrderStore>>()));
        services.AddPersistence(database);
        services.TryAddSingleton(seed ?? new SeedOptions());
        services.TryAddSingleton<IPasswordHasher, BCryptPasswordHasher>();

        services.AddScoped<IAuditService>(sp => new AuditService(
            sp.GetRequiredService<GroceryDbContext>(), sp.GetRequiredService<TimeProvider>(), sp.GetService<ICurrentUser>()));
        services.AddScoped<IDatabaseInitializer, DatabaseInitializer>();

        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IRoleRepository, RoleRepository>();
        services.AddScoped<ICategoryRepository, CategoryRepository>();
        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<IPriceHistoryRepository, PriceHistoryRepository>();
        services.AddScoped<IPromotionRepository, PromotionRepository>();
        services.AddScoped<IProductImportExportService, ClosedXmlProductImportExportService>();
        services.AddSingleton<IReportWorkbookWriter, ClosedXmlReportWorkbookWriter>();
        services.AddScoped<ICustomerRepository, CustomerRepository>();
        services.AddScoped<ISupplierRepository, SupplierRepository>();
        services.AddScoped<ISaleRepository, SaleRepository>();
        services.AddScoped<ISaleReturnRepository, SaleReturnRepository>();
        services.AddScoped<IStockMovementRepository, StockMovementRepository>();
        services.AddScoped<IStockLotRepository, StockLotRepository>();
        services.AddScoped<IGoodsReceiptRepository, GoodsReceiptRepository>();
        services.AddScoped<ISupplierPaymentRepository, SupplierPaymentRepository>();
        services.AddScoped<ICustomerPaymentRepository, CustomerPaymentRepository>();
        services.AddScoped<ICustomerDebtTransactionRepository, CustomerDebtTransactionRepository>();
        services.AddScoped<ISupplierReturnRepository, SupplierReturnRepository>();
        services.AddScoped<IShiftRepository, ShiftRepository>();
        services.AddScoped<IAuditLogRepository, AuditLogRepository>();
        services.AddScoped<IAppSettingRepository, AppSettingRepository>();
        return services;
    }

    /// <summary>
    /// Registers the database for the configured provider. <see cref="GroceryDbContext"/> and <see cref="IUnitOfWork"/>
    /// resolve to the same scoped instance, so repositories and the unit of work share one change tracker.
    /// </summary>
    public static IServiceCollection AddPersistence(this IServiceCollection services, DatabaseOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(options);
        services.AddScoped(sp => new AuditableEntityInterceptor(
            sp.GetRequiredService<TimeProvider>(), sp.GetService<ICurrentUser>()));

        switch (options.Provider)
        {
            case DatabaseProvider.Sqlite:
                services.AddDbContext<GroceryDbContext, SqliteGroceryDbContext>((sp, builder) =>
                    Configure(builder.UseSqlite(options.ConnectionString, DbContextFactories.Sqlite), sp, options));
                services.AddScoped<IDatabaseBackupEngine, SqliteBackupEngine>();
                break;
            case DatabaseProvider.SqlServer:
                services.AddDbContext<GroceryDbContext, SqlServerGroceryDbContext>((sp, builder) =>
                    Configure(builder.UseSqlServer(options.ConnectionString, DbContextFactories.SqlServer), sp, options));
                services.AddScoped<IDatabaseBackupEngine, SqlServerBackupEngine>();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(options), options.Provider, "Unknown database provider.");
        }

        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<GroceryDbContext>());
        return services;
    }

    /// <summary>
    /// Routes <c>Microsoft.Extensions.Logging</c> (<c>ILogger&lt;T&gt;</c>, EF Core) to Serilog files built from
    /// <paramref name="options"/>. Pass <paramref name="logger"/> to reuse a bootstrap logger created at start-up
    /// (it is then flushed and disposed with the container); otherwise one is created on first use.
    /// </summary>
    public static IServiceCollection AddGroceryLogging(
        this IServiceCollection services, LoggingOptions options, Serilog.ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        services.TryAddSingleton(options);
        services.TryAddSingleton<Serilog.ILogger>(sp =>
            logger ?? SerilogConfiguration.CreateLogger(options, () => sp.GetService<ICurrentUser>()));
        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.SetMinimumLevel(LogLevel.Trace); // Serilog applies the configured levels.
        });
        services.AddSingleton<ILoggerProvider>(sp => new SerilogLoggerProvider(sp.GetRequiredService<Serilog.ILogger>(), dispose: false));
        return services;
    }

    private static void Configure(DbContextOptionsBuilder builder, IServiceProvider services, DatabaseOptions options)
    {
        builder.AddInterceptors(services.GetRequiredService<AuditableEntityInterceptor>());
        if (options.EnableSensitiveDataLogging)
        {
            builder.EnableSensitiveDataLogging();
        }
    }
}
