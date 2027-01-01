using GroceryPOS.Presentation.Auditing;
using GroceryPOS.Presentation.Authentication;
using GroceryPOS.Presentation.Backup;
using GroceryPOS.Presentation.Catalog;
using GroceryPOS.Presentation.Dashboard;
using GroceryPOS.Presentation.Inventory;
using GroceryPOS.Presentation.Partners;
using GroceryPOS.Presentation.Promotions;
using GroceryPOS.Presentation.Purchasing;
using GroceryPOS.Presentation.Reports;
using GroceryPOS.Presentation.Sales;
using GroceryPOS.Presentation.Settings;
using GroceryPOS.Presentation.Shifts;
using GroceryPOS.Presentation.Users;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Presentation;

public static class DependencyInjection
{
    /// <summary>
    /// Registers presenters as transient: each screen or dialog gets its own presenter, which opens a
    /// DI scope per action, so presenters can be resolved from the root provider.
    /// </summary>
    public static IServiceCollection AddPresentation(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddTransient<CategoryListPresenter>();
        services.AddTransient<CategoryEditPresenter>();
        services.AddTransient<ProductListPresenter>();
        services.AddTransient<ProductEditPresenter>();
        services.AddTransient<ProductUnitsPresenter>();
        services.AddTransient<BarcodeLabelPresenter>();
        services.AddTransient<PriceHistoryPresenter>();
        services.AddTransient<PromotionListPresenter>();
        services.AddTransient<PromotionEditPresenter>();
        services.AddTransient<SupplierListPresenter>();
        services.AddTransient<SupplierEditPresenter>();
        services.AddTransient<CustomerListPresenter>();
        services.AddTransient<CustomerEditPresenter>();
        services.AddTransient<CustomerDebtPresenter>();
        services.AddTransient<CustomerCollectionPresenter>();
        services.AddTransient<CustomerCreditPresenter>();
        services.AddTransient<UserListPresenter>();
        services.AddTransient<UserEditPresenter>();
        services.AddTransient<ResetPasswordPresenter>();
        services.AddTransient<LoginPresenter>();
        services.AddTransient<ChangePasswordPresenter>();
        services.AddTransient<RolePermissionPresenter>();
        services.AddTransient<RoleEditPresenter>();
        services.AddTransient<InventoryPresenter>();
        services.AddTransient<StockAdjustmentPresenter>();
        services.AddTransient<LotWriteOffPresenter>();
        services.AddTransient<StockCountPresenter>();
        services.AddTransient<PurchasePresenter>();
        services.AddTransient<SupplierDebtPresenter>();
        services.AddTransient<SupplierPaymentPresenter>();
        services.AddTransient<GoodsReceiptEditorPresenter>();
        services.AddTransient<SupplierReturnEditorPresenter>();
        services.AddTransient<ShiftPresenter>();
        services.AddTransient<OpenShiftPresenter>();
        services.AddTransient<CashMovementPresenter>();
        services.AddTransient<CloseShiftPresenter>();
        services.AddTransient<SettingsPresenter>();
        services.AddTransient<BackupPresenter>();
        services.AddTransient<AuditLogPresenter>();
        services.AddTransient<DashboardPresenter>();
        services.AddTransient<ReportsPresenter>();
        services.AddTransient<ReturnPresenter>();
        services.AddTransient<PosPresenter>();
        services.AddTransient<PriceCheckPresenter>();
        services.AddTransient<ParkedOrdersPresenter>();
        services.AddTransient<ProductSearchPresenter>();
        return services;
    }
}
