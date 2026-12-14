using GroceryPOS.App.Forms.Purchasing;
using GroceryPOS.App.Forms.Shared;
using GroceryPOS.Application.Partners;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Partners;
using GroceryPOS.Presentation.Purchasing;
using GroceryPOS.UI.Controls.Buttons;
using GroceryPOS.UI.Controls.Display;
using GroceryPOS.UI.Controls.Display.Core;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Grids;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Inputs;
using GroceryPOS.UI.Controls.Navigation;
using GroceryPOS.UI.Controls.Theming;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.App.Forms.Partners;

/// <summary>
/// Công nợ KH: KPI cards (total receivable, collected in the period, over-limit customers, largest debt), a "Khách
/// đang nợ" tab and a "Phiếu thu nợ" tab with the collections of the period (cancel with a reason). Thu nợ (F6),
/// Sổ công nợ (F7), Hạn mức &amp; công nợ (F8), F5 reloads. Passive MVP view of <see cref="CustomerDebtPresenter"/>.
/// </summary>
internal sealed class CustomerDebtScreen : BaseUserControl, ICustomerDebtView
{
    private readonly IServiceProvider _services;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly CustomerDebtPresenter _presenter;
    private readonly StatCard _total;
    private readonly StatCard _collected;
    private readonly StatCard _overLimit;
    private readonly StatCard _largest;
    private readonly ModernDatePicker _from;
    private readonly ModernDatePicker _to;
    private readonly ModernTabControl _tabs;
    private readonly ModernTabPage _receivablesPage;
    private readonly ModernTabPage _paymentsPage;
    private readonly ModernDataGrid _receivablesGrid;
    private readonly ModernDataGrid _paymentsGrid;
    private readonly ModernButton _collect;
    private readonly ModernButton _ledger;
    private readonly ModernButton _credit;
    private readonly ModernButton _cancelPayment;

    public CustomerDebtScreen(IServiceProvider services)
    {
        _services = services;
        _scopeFactory = services.GetRequiredService<IServiceScopeFactory>();
        _presenter = services.GetRequiredService<CustomerDebtPresenter>();
        _presenter.Attach(this);

        // ---- KPI row + actions --------------------------------------------------------------------------
        _total = Stat("Tổng nợ phải thu", Glyphs.Money, BadgeKind.Warning);
        _collected = Stat("Đã thu nợ trong kỳ", Glyphs.Accept, BadgeKind.Success);
        _overLimit = Stat("Vượt hạn mức", Glyphs.Warning, BadgeKind.Neutral);
        _largest = Stat("Nợ lớn nhất", Glyphs.People, BadgeKind.Primary);
        var stats = new StatCardRow { Padding = new Padding(24, 0, 24, 0) };
        stats.AddCards(_total, _collected, _overLimit, _largest);

        _collect = Action("Thu nợ (F6)", Glyphs.Money, ButtonVariant.Primary, () => _presenter.CollectAsync(SelectedCustomerId));
        _collect.Visible = _presenter.CanCollect;
        _ledger = Action("Sổ công nợ (F7)", Glyphs.History, ButtonVariant.Secondary, () =>
        {
            _presenter.ShowLedger(SelectedCustomerId);
            return Task.CompletedTask;
        });
        _credit = Action("Hạn mức & công nợ (F8)", Glyphs.Edit, ButtonVariant.Secondary, () => _presenter.EditCreditAsync(SelectedCustomerId));
        _credit.Visible = _presenter.CanManageCredit;
        var refresh = Action("Làm mới", Glyphs.Refresh, ButtonVariant.Ghost, RefreshDataAsync);
        var actions = ScreenLayout.Toolbar(_collect, _ledger, _credit, refresh);

        // ---- Period filter (collections, KPIs) ---------------------------------------------------------
        var period = DocumentPeriod.ThisMonth(DateTime.Today);
        _from = new ModernDatePicker { Width = 140, Value = period.From, ReserveMessageSpace = false };
        _to = new ModernDatePicker { Width = 140, Value = period.To, ReserveMessageSpace = false };
        _from.ValueChanged += async (_, _) => await _presenter.FilterAsync(CurrentPeriod());
        _to.ValueChanged += async (_, _) => await _presenter.FilterAsync(CurrentPeriod());
        var filter = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, WrapContents = false, Padding = new Padding(24, 4, 24, 0) };
        filter.Controls.AddRange([
            new Label { Text = "Phiếu thu từ", AutoSize = true, Margin = new Padding(0, 12, 6, 0) }, _from,
            new Label { Text = "đến", AutoSize = true, Margin = new Padding(8, 12, 6, 0) }, _to,
        ]);

        // ---- Receivables tab ----------------------------------------------------------------------------
        _receivablesGrid = new ModernDataGrid
        {
            Dock = DockStyle.Fill,
            EmptyText = "Không khách hàng nào đang nợ. 👍 Đặt hạn mức ghi nợ cho khách ở màn hình Khách hàng.",
            SearchPlaceholder = "Tìm mã, tên, SĐT khách hàng…",
        };
        _receivablesGrid.AddTextColumn(nameof(CustomerReceivableRow.Code), "Mã KH", width: 100);
        _receivablesGrid.AddTextColumn(nameof(CustomerReceivableRow.Name), "Khách hàng");
        _receivablesGrid.AddTextColumn(nameof(CustomerReceivableRow.Phone), "Điện thoại", width: 120);
        _receivablesGrid.AddMoneyColumn(nameof(CustomerReceivableRow.DebtBalance), "Đang nợ", width: 140);
        _receivablesGrid.AddTextColumn(nameof(CustomerReceivableRow.LimitText), "Hạn mức", width: 130);
        _receivablesGrid.AddTextColumn(nameof(CustomerReceivableRow.StatusText), "Tình trạng", width: 200);
        _receivablesGrid.AddDateColumn(nameof(CustomerReceivableRow.LastActivityAt), "Phát sinh gần nhất", width: 150, withTime: true);
        _receivablesGrid.RowActivated += async (_, e) =>
        {
            var id = ((CustomerReceivableRow)e.Item).CustomerId;
            if (_presenter.CanCollect)
            {
                await _presenter.CollectAsync(id);
            }
            else
            {
                _presenter.ShowLedger(id);
            }
        };
        _receivablesGrid.SelectionChanged += (_, _) => UpdateButtons();
        _receivablesGrid.InnerGrid.CellFormatting += OnReceivableCellFormatting;
        _receivablesPage = new ModernTabPage("Khách đang nợ") { IconGlyph = Glyphs.People, BadgeKind = BadgeKind.Warning, Padding = new Padding(0, 8, 0, 0) };
        _receivablesPage.Controls.Add(_receivablesGrid);

        // ---- Collections tab ----------------------------------------------------------------------------
        _paymentsGrid = new ModernDataGrid { Dock = DockStyle.Fill, EmptyText = "Chưa có phiếu thu nợ trong kỳ.", SearchPlaceholder = "Tìm số phiếu, khách hàng, chứng từ…" };
        _paymentsGrid.AddTextColumn(nameof(CustomerPaymentRow.Code), "Số phiếu", width: 140);
        _paymentsGrid.AddDateColumn(nameof(CustomerPaymentRow.PaidAt), "Ngày thu", width: 140, withTime: true);
        _paymentsGrid.AddTextColumn(nameof(CustomerPaymentRow.CustomerName), "Khách hàng");
        _paymentsGrid.AddTextColumn(nameof(CustomerPaymentRow.MethodName), "Hình thức", width: 120);
        _paymentsGrid.AddMoneyColumn(nameof(CustomerPaymentRow.Amount), "Số tiền", width: 130);
        _paymentsGrid.AddMoneyColumn(nameof(CustomerPaymentRow.DebtAfter), "Còn nợ sau thu", width: 140);
        _paymentsGrid.AddTextColumn(nameof(CustomerPaymentRow.Reference), "Chứng từ", width: 130);
        _paymentsGrid.AddTextColumn(nameof(CustomerPaymentRow.StatusName), "Trạng thái", width: 170);
        _paymentsGrid.SelectionChanged += (_, _) => UpdateButtons();
        _paymentsGrid.RowActivated += (_, e) => _presenter.ShowLedger(((CustomerPaymentRow)e.Item).CustomerId);
        _paymentsGrid.InnerGrid.CellFormatting += OnPaymentCellFormatting;
        _cancelPayment = new ModernButton { Text = "Hủy phiếu thu", Variant = ButtonVariant.Danger, IconGlyph = Glyphs.Cancel, Enabled = false, Visible = _presenter.CanManageCredit, Margin = new Padding(8, 0, 0, 0) };
        _cancelPayment.Click += async (_, _) => await _presenter.CancelPaymentAsync(_paymentsGrid.GetSelected<CustomerPaymentRow>());
        _paymentsGrid.ToolbarItems.Controls.Add(_cancelPayment);
        _paymentsPage = new ModernTabPage("Phiếu thu nợ") { IconGlyph = Glyphs.Document, Padding = new Padding(0, 8, 0, 0) };
        _paymentsPage.Controls.Add(_paymentsGrid);

        _tabs = new ModernTabControl { Dock = DockStyle.Fill };
        _tabs.TabPages.Add(_receivablesPage);
        _tabs.TabPages.Add(_paymentsPage);
        _tabs.SelectedIndexChanged += (_, _) => UpdateButtons();

        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(24, 0, 24, 24) };
        body.Controls.Add(_tabs);

        Controls.Add(body);
        Controls.Add(filter);
        Controls.Add(stats);
        Controls.Add(actions);
        UpdateButtons();
    }

    bool IView.IsAlive => IsAlive;

    /// <summary>Customer of the selected row on the current tab.</summary>
    private int? SelectedCustomerId =>
        _tabs.SelectedTab == _receivablesPage
            ? _receivablesGrid.GetSelected<CustomerReceivableRow>()?.CustomerId
            : _paymentsGrid.GetSelected<CustomerPaymentRow>()?.CustomerId;

    public override Task RefreshDataAsync() => _presenter.LoadAsync(CurrentPeriod());

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.F6 when _presenter.CanCollect:
                Run(() => _presenter.CollectAsync(SelectedCustomerId));
                return true;
            case Keys.F7:
                _presenter.ShowLedger(SelectedCustomerId);
                return true;
            case Keys.F8 when _presenter.CanManageCredit:
                Run(() => _presenter.EditCreditAsync(SelectedCustomerId));
                return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>Fire-and-forget from a key press; exceptions still reach the global handler.</summary>
    private static async void Run(Func<Task> work) => await work();

    private static ModernButton Action(string text, string glyph, ButtonVariant variant, Func<Task> onClick)
    {
        var button = new ModernButton { Text = text, IconGlyph = glyph, Variant = variant, AutoSize = true, Height = 40, Margin = new Padding(8, 0, 0, 0) };
        button.Click += async (_, _) => await onClick();
        return button;
    }

    private static StatCard Stat(string caption, string glyph, BadgeKind accent) => new()
    {
        Caption = caption,
        Glyph = glyph,
        Accent = accent,
        Value = "–",
        Margin = new Padding(0, 0, 16, 0),
    };

    private DocumentPeriod CurrentPeriod() => new(_from.Value, _to.Value);

    private void UpdateButtons()
    {
        var customerId = SelectedCustomerId;
        _ledger.Enabled = customerId is not null;
        _credit.Enabled = customerId is not null;
        _collect.Enabled = _presenter.CanCollectFrom(customerId);
        _cancelPayment.Enabled = _presenter.CanCancel(_paymentsGrid.GetSelected<CustomerPaymentRow>());
    }

    private void OnReceivableCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || _receivablesGrid.InnerGrid.Rows[e.RowIndex].Tag is not CustomerReceivableRow row || e.CellStyle is not { } style)
        {
            return;
        }

        if (row.StatusTone == Tone.Danger
            && _receivablesGrid.Columns[e.ColumnIndex].DataPropertyName is nameof(CustomerReceivableRow.StatusText) or nameof(CustomerReceivableRow.DebtBalance))
        {
            style.ForeColor = ThemeManager.Current.Colors.Danger;
        }
    }

    private void OnPaymentCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || _paymentsGrid.InnerGrid.Rows[e.RowIndex].Tag is not CustomerPaymentRow row || e.CellStyle is not { } style)
        {
            return;
        }

        var tone = _paymentsGrid.Columns[e.ColumnIndex].DataPropertyName == nameof(CustomerPaymentRow.StatusName) && row.IsCancelled
            ? row.StatusTone
            : row.RowTone;
        var colors = ThemeManager.Current.Colors;
        style.ForeColor = tone switch
        {
            Tone.Muted => colors.TextMuted,
            Tone.Danger => colors.Danger,
            _ => style.ForeColor,
        };
    }

    void ICustomerDebtView.ShowReceivables(IReadOnlyList<CustomerReceivableRow> rows)
    {
        _receivablesGrid.SetItems(rows);
        _receivablesPage.BadgeCount = rows.Count;
        UpdateButtons();
    }

    void ICustomerDebtView.ShowPayments(IReadOnlyList<CustomerPaymentRow> rows)
    {
        _paymentsGrid.SetItems(rows);
        UpdateButtons();
    }

    void ICustomerDebtView.ShowSummary(CustomerDebtSummary summary)
    {
        _total.Value = summary.TotalText;
        _total.Note = summary.TotalNote;
        _collected.Value = summary.CollectedText;
        _collected.Note = summary.CollectedNote;
        _overLimit.Value = summary.OverLimitText;
        _overLimit.Note = summary.OverLimitNote;
        _overLimit.Accent = summary.OverLimitTone == Tone.Danger ? BadgeKind.Danger : BadgeKind.Neutral;
        _largest.Value = summary.LargestText;
        _largest.Note = summary.LargestNote;
    }

    void ICustomerDebtView.ShowPeriodError(string? message)
    {
        if (message is null)
        {
            _from.ClearValidation();
        }
        else
        {
            _from.SetError(message);
        }
    }

    CustomerPaymentDto? ICustomerDebtView.OpenCollection(CustomerCreditDto customer)
    {
        using var dialog = new CustomerCollectionDialog(_services.GetRequiredService<CustomerCollectionPresenter>().For(customer));
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.Payment : null;
    }

    CustomerCreditDto? ICustomerDebtView.OpenCredit(CustomerCreditDto customer)
    {
        using var dialog = new CustomerCreditDialog(_services.GetRequiredService<CustomerCreditPresenter>().For(customer));
        dialog.ShowDialog(this);
        return dialog.Saved; // a limit saved before a failed adjustment still counts
    }

    void ICustomerDebtView.OpenLedger(int customerId)
    {
        using var form = new CustomerDebtLedgerForm(_scopeFactory, customerId);
        form.ShowDialog(this);
    }

    string? ICustomerDebtView.AskReason(string title, string message, IReadOnlyList<string> suggestions)
    {
        using var prompt = new ReasonPromptDialog(title, message, suggestions, required: true);
        return prompt.ShowDialog(this) == DialogResult.OK ? prompt.Reason : null;
    }

    void IView.ShowWarning(string message, string title) => ShowWarning(message, title);

    void IView.ShowInfo(string message, string title) => ShowInfo(message, title);

    bool IView.Confirm(string message, string title, string confirmText, bool danger) =>
        Confirm(message, title, confirmText, danger: danger);

    void IView.ToastSuccess(string message, string? title) => ToastSuccess(message, title);

    void IView.ToastError(string message, string? title) => ToastError(message, title);
}
