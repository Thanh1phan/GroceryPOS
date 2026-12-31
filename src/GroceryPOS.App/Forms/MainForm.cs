using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Authentication;
using GroceryPOS.App.Forms.Inventory;
using GroceryPOS.App.Forms.Partners;
using GroceryPOS.App.Forms.Purchasing;
using GroceryPOS.App.Forms.Reports;
using GroceryPOS.App.Forms.Pos;
using GroceryPOS.App.Forms.Dashboard;
using GroceryPOS.App.Forms.Promotions;
using GroceryPOS.App.Forms.Screens;
using GroceryPOS.App.Forms.Settings;
using GroceryPOS.App.Forms.Shifts;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Presentation.Authentication;
using GroceryPOS.UI.Controls.Feedback;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Navigation;
using GroceryPOS.UI.Controls.Navigation.Core;
using GroceryPOS.UI.Controls.Theming;
using Microsoft.Extensions.DependencyInjection;

using GroceryPOS.App.Forms.Dialogs;
using GroceryPOS.Infrastructure.Hosting;

namespace GroceryPOS.App.Forms;

/// <summary>Application shell: sidebar + top bar around a content area that swaps per selected menu item.</summary>
public sealed class MainForm : Form
{
    private static readonly NavMenu Menu = new(new[]
    {
        new NavSection(null, new[]
        {
            new NavItem("dashboard", "Tổng quan", Glyphs.Home, new[] { Permissions.DashboardView }),
        }),
        new NavSection("Bán hàng", new[]
        {
            new NavItem("pos", "Bán hàng", Glyphs.Shop, new[] { Permissions.SalesCreate }, "F2"),
            new NavItem("returns", "Trả hàng", Glyphs.Return, new[] { Permissions.ReturnsCreate }),
            new NavItem("shifts", "Ca làm việc", Glyphs.Calculator, new[] { Permissions.ShiftsManage, Permissions.ShiftsSupervise }),
        }),
        new NavSection("Kho hàng", new[]
        {
            new NavItem("categories", "Danh mục sản phẩm", Glyphs.List, new[] { Permissions.CategoriesManage }),
            new NavItem("products", "Sản phẩm", Glyphs.Package, new[] { Permissions.ProductsView }),
            new NavItem("promotions", "Khuyến mãi", Glyphs.Money, new[] { Permissions.PromotionsManage }),
            new NavItem("inventory", "Tồn kho", Glyphs.List, new[] { Permissions.InventoryView }),
            new NavItem("purchases", "Nhập hàng", Glyphs.Document, new[] { Permissions.PurchasesManage }),
        }),
        new NavSection("Đối tác", new[]
        {
            new NavItem("customers", "Khách hàng", Glyphs.People, new[] { Permissions.CustomersView }),
            new NavItem("customer-debt", "Công nợ KH", Glyphs.Money, new[] { Permissions.CustomerDebtCollect, Permissions.CustomerCreditManage, Permissions.ReportsView }),
            new NavItem("suppliers", "Nhà cung cấp", Glyphs.People, new[] { Permissions.SuppliersManage, Permissions.PurchasesManage, Permissions.SupplierPaymentsManage }),
            new NavItem("supplier-debt", "Công nợ NCC", Glyphs.Money, new[] { Permissions.SupplierPaymentsManage, Permissions.PurchasesManage }),
        }),
        new NavSection("Báo cáo & Hệ thống", new[]
        {
            new NavItem("reports", "Báo cáo", Glyphs.Chart, new[] { Permissions.ReportsView }),
            new NavItem("users", "Người dùng", Glyphs.People, new[] { Permissions.UsersView, Permissions.UsersManage }),
            new NavItem("roles", "Phân quyền", Glyphs.Admin, new[] { Permissions.RolesManage }),
            new NavItem("audit-log", "Nhật ký hệ thống", Glyphs.History, new[] { Permissions.AuditLogView }),
            new NavItem("settings", "Cấu hình", Glyphs.Settings, new[] { Permissions.SettingsManage }),
            new NavItem("backup", "Sao lưu dữ liệu", Glyphs.Save, new[] { Permissions.SystemBackup }),
        }),
    });

    private readonly IServiceProvider _services;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ICurrentUser _currentUser;
    private readonly SidebarNav _sidebar;
    private readonly TopBar _topBar;
    private readonly Panel _content;
    private bool _leaveConfirmed;

    public MainForm(IServiceProvider services, ICurrentUser currentUser)
    {
        _services = services;
        _scopeFactory = services.GetRequiredService<IServiceScopeFactory>();
        _currentUser = currentUser;

        Text = "GroceryPOS";
        Icon = Hosting.AppInfo.Icon ?? Icon;
        ClientSize = new Size(1200, 760);
        StartPosition = FormStartPosition.CenterScreen;
        WindowState = FormWindowState.Maximized;

        _sidebar = new SidebarNav
        {
            PermissionFilter = _currentUser.HasPermission,
            Menu = Menu,
        };
        _sidebar.ItemSelecting += (_, e) => e.Cancel = !CanLeaveScreen();
        _sidebar.ItemSelected += (_, e) => ShowScreen(e.Item.Key, e.Item.Text);

        _topBar = new TopBar
        {
            ShowNotifications = true,
            UserMenu = BuildUserMenu(),
        };
        _topBar.SetUser(_currentUser.Session?.FullName, _currentUser.Session?.RoleName, _currentUser.Session?.Username);

        _content = new Panel { Dock = DockStyle.Fill };

        Controls.Add(_content);
        Controls.Add(_topBar);
        Controls.Add(_sidebar);

        Load += (_, _) =>
        {
            ThemeManager.Track(this);
            // Selecting raises ItemSelected, which shows the screen. Users without the dashboard start on
            // the first screen they may open.
            var start = Menu.Filter(_currentUser.HasPermission).Items.FirstOrDefault();
            if (!_sidebar.SelectItem("dashboard") && (start is null || !_sidebar.SelectItem(start.Key)))
            {
                ShowScreen(string.Empty, "Tổng quan");
            }
        };
    }

    /// <summary>Raised after the user signs out, so the host can show the login screen again.</summary>
    public event EventHandler? SignedOut;

    private ContextMenuStrip BuildUserMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Đổi mật khẩu", null, (_, _) => ChangePassword());
        menu.Items.Add("Thông tin phần mềm", null, (_, _) => ShowAbout());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Đăng xuất", null, async (_, _) => await SignOutAsync());
        return menu;
    }

    private void ChangePassword()
    {
        using var dialog = new ChangePasswordForm(_services.GetRequiredService<ChangePasswordPresenter>().For(mandatory: false));
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            Toaster.Success(this, "Đã đổi mật khẩu. Lần đăng nhập sau hãy dùng mật khẩu mới.");
        }
    }

    private void ShowAbout()
    {
        using var scope = _scopeFactory.CreateScope();
        using var dialog = new AboutDialog(scope.ServiceProvider.GetRequiredService<SupportInfo>());
        dialog.ShowDialog(this);
    }

    private async Task SignOutAsync()
    {
        if (!CanLeaveScreen())
        {
            return;
        }

        _leaveConfirmed = true;
        using var scope = _scopeFactory.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<IAuthService>();
        await auth.LogoutAsync();
        SignedOut?.Invoke(this, EventArgs.Empty);
        Close();
    }

    /// <summary>
    /// Asks the open screen whether it may go away (e.g. unsaved permission changes); closing the window asks too.
    /// </summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_leaveConfirmed && e.CloseReason is CloseReason.UserClosing && !CanLeaveScreen())
        {
            e.Cancel = true;
            return;
        }

        base.OnFormClosing(e);
    }

    private bool CanLeaveScreen() => _content.Controls.Count == 0 || _content.Controls[0] is not BaseUserControl screen || screen.CanLeave();

    private void ShowScreen(string key, string title)
    {
        _topBar.SetPage(title);

        // Dispose the previous screen: it unsubscribes from theme changes and stops its pending work
        // (screens check IsAlive after every await). Controls.Clear alone would keep it alive. Disposal is posted
        // so a screen that navigated from its own click handler (dashboard shortcuts) finishes that handler first.
        var previous = _content.Controls.Cast<Control>().ToList();
        _content.Controls.Clear();
        foreach (var old in previous)
        {
            if (IsHandleCreated)
            {
                BeginInvoke(old.Dispose);
            }
            else
            {
                old.Dispose();
            }
        }

        Control screen = key switch
        {
            "dashboard" => new DashboardScreen(_services, Navigate),
            "pos" => new PosScreen(_services),
            "returns" => new ReturnScreen(_services),
            "categories" => new CategoryListScreen(_services),
            "products" => new ProductListScreen(_services),
            "promotions" => new PromotionListScreen(_services),
            "inventory" => new InventoryScreen(_services, openExpiring: _openExpiring),
            "purchases" => new PurchaseScreen(_services),
            "customers" => new CustomerListScreen(_services),
            "customer-debt" => new CustomerDebtScreen(_services),
            "suppliers" => new SupplierListScreen(_services),
            "supplier-debt" => new SupplierDebtScreen(_services),
            "users" => new UserListScreen(_services),
            "roles" => new RolePermissionScreen(_services),
            "shifts" => new ShiftScreen(_services),
            "reports" => new ReportsScreen(_services),
            "audit-log" => new AuditLogScreen(_services),
            "settings" => new SettingsScreen(_services),
            "backup" => new BackupScreen(_services),
            _ => BuildPlaceholder(title),
        };
        screen.Dock = DockStyle.Fill;
        _content.Controls.Add(screen);
        ThemeManager.Apply(screen);
    }

    /// <summary>Set by the "inventory#expiry" shortcut: the next Tồn kho screen opens on its "Sắp hết hạn" tab.</summary>
    private bool _openExpiring;

    /// <summary>
    /// Opens a screen from a shortcut (dashboard quick actions), keeping the sidebar selection in sync.
    /// "inventory#expiry" opens Tồn kho on its "Sắp hết hạn" tab.
    /// </summary>
    private void Navigate(string key)
    {
        if (key == "inventory#expiry")
        {
            _openExpiring = true;
            key = "inventory";
        }

        _sidebar.SelectItem(key); // raises ItemSelected → ShowScreen
        _openExpiring = false;
    }

    private static Control BuildPlaceholder(string title) => new Label
    {
        Text = $"Màn hình \"{title}\" đang được xây dựng.",
        TextAlign = ContentAlignment.MiddleCenter,
        Font = ThemeFonts.Get(FontRole.Title),
    };
}
