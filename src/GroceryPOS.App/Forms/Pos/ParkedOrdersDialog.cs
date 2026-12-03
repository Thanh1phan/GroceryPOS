using GroceryPOS.Application.Sales;
using GroceryPOS.Presentation.Sales;
using GroceryPOS.UI.Controls.Buttons;
using GroceryPOS.UI.Controls.Feedback;
using GroceryPOS.UI.Controls.Grids;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms.Pos;

/// <summary>
/// Đơn đang chờ (F11): parked carts, oldest first. Enter / double-click resumes, Delete discards after a confirmation,
/// "Xóa đơn cũ" clears every order left more than <see cref="ParkedOrderRules.StaleAfter"/> (shown in amber).
/// Passive MVP view of <see cref="ParkedOrdersPresenter"/>.
/// </summary>
internal sealed class ParkedOrdersDialog : Form, IParkedOrdersView
{
    private readonly ParkedOrdersPresenter _presenter;
    private readonly ToneLabel _summary;
    private readonly ModernDataGrid _grid;
    private readonly ModernButton _resume;
    private readonly ModernButton _discard;
    private readonly ModernButton _discardStale;

    public ParkedOrdersDialog(ParkedOrdersPresenter presenter)
    {
        _presenter = presenter;
        Text = "Đơn đang chờ";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ClientSize = new Size(900, 500);
        MinimumSize = new Size(640, 360);
        Padding = new Padding(16);

        var hint = new Label { Dock = DockStyle.Top, Height = 26, Text = presenter.Hint };
        _summary = new ToneLabel { Dock = DockStyle.Top, Height = 26, Tone = LabelTone.Muted };

        _grid = new ModernDataGrid
        {
            Dock = DockStyle.Fill,
            ShowSearch = false,
            ShowPager = false,
            PageSize = ParkedOrderRules.MaxParked,
            EmptyText = "Không có đơn nào đang chờ.",
        };
        _grid.AddTextColumn(nameof(ParkedOrderRow.Label), "Đơn", width: 170);
        _grid.AddTextColumn(nameof(ParkedOrderRow.Preview), "Sản phẩm");
        _grid.AddNumberColumn(nameof(ParkedOrderRow.LineCount), "Mặt hàng", width: 80);
        _grid.AddMoneyColumn(nameof(ParkedOrderRow.Total), "Tạm tính", width: 120);
        _grid.AddTextColumn(nameof(ParkedOrderRow.Customer), "Khách hàng", width: 140);
        _grid.AddTextColumn(nameof(ParkedOrderRow.ParkedBy), "Người lưu", width: 120);
        _grid.AddTextColumn(nameof(ParkedOrderRow.Age), "Lưu lúc", width: 110);
        _grid.RowActivated += (_, _) => Resume();
        _grid.SelectionChanged += (_, _) => Render();
        _grid.InnerGrid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex >= 0 && _grid.InnerGrid.Rows[e.RowIndex].DataBoundItem is ParkedOrderRow { IsStale: true })
            {
                e.CellStyle!.ForeColor = ThemeManager.Current.Colors.Warning;
            }
        };
        _grid.InnerGrid.KeyDown += async (_, e) =>
        {
            if (e.KeyCode == Keys.Delete)
            {
                e.Handled = true;
                await _presenter.DiscardAsync(_grid.GetSelected<ParkedOrderRow>());
            }
        };

        _resume = new ModernButton { Text = "Gọi lại (Enter)", Variant = ButtonVariant.Primary, IconGlyph = Glyphs.Cart, Dock = DockStyle.Right, AutoFitWidth = true };
        _resume.Click += (_, _) => Resume();
        _discard = new ModernButton { Text = "Xóa đơn (Del)", Variant = ButtonVariant.Danger, IconGlyph = Glyphs.Delete, Dock = DockStyle.Left, AutoFitWidth = true };
        _discard.Click += async (_, _) => await _presenter.DiscardAsync(_grid.GetSelected<ParkedOrderRow>());
        _discardStale = new ModernButton { Text = presenter.DiscardStaleText, Variant = ButtonVariant.Secondary, IconGlyph = Glyphs.Delete, Dock = DockStyle.Left, AutoFitWidth = true, Visible = false };
        _discardStale.Click += async (_, _) => await _presenter.DiscardStaleAsync();
        var close = new ModernButton { Text = "Đóng (Esc)", Variant = ButtonVariant.Secondary, Dock = DockStyle.Right, AutoFitWidth = true, DialogResult = DialogResult.Cancel };
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(0, 12, 0, 0) };
        footer.Controls.AddRange([_resume, new Panel { Dock = DockStyle.Right, Width = 8 }, close, _discardStale, new Panel { Dock = DockStyle.Left, Width = 8 }, _discard]);

        CancelButton = close;
        Controls.Add(_grid);
        Controls.Add(_summary);
        Controls.Add(hint);
        Controls.Add(footer);

        _presenter.Attach(this);
        Load += async (_, _) =>
        {
            ThemeManager.Track(this);
            await _presenter.LoadAsync();
            if (IsAlive)
            {
                _grid.InnerGrid.Focus();
            }
        };
    }

    /// <summary>The order the cashier chose to resume.</summary>
    public Guid? SelectedOrderId => _presenter.Chosen;

    /// <summary>Orders still parked when the dialog closed (for the POS badge); null when the list could not be read.</summary>
    public int? RemainingCount => _presenter.Remaining;

    public bool IsAlive => !IsDisposed && !Disposing && IsHandleCreated;

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Enter && _grid.InnerGrid.Focused)
        {
            Resume();
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void Resume()
    {
        if (_presenter.Resume(_grid.GetSelected<ParkedOrderRow>()))
        {
            DialogResult = DialogResult.OK;
        }
    }

    public void ShowRows(IReadOnlyList<ParkedOrderRow> rows, Guid? select)
    {
        _grid.SetItems(rows.ToList());
        if (select is { } id)
        {
            foreach (DataGridViewRow row in _grid.InnerGrid.Rows)
            {
                if (row.DataBoundItem is ParkedOrderRow item && item.Id == id)
                {
                    row.Selected = true;
                    _grid.InnerGrid.CurrentCell = row.Cells[0];
                    break;
                }
            }
        }
    }

    public void Render()
    {
        var (text, tone) = _presenter.Summary;
        _summary.Text = text;
        _summary.Tone = tone.ToLabelTone();
        var usable = _presenter.CanUse(_grid.GetSelected<ParkedOrderRow>());
        _resume.Enabled = usable;
        _discard.Enabled = usable;
        _discardStale.Text = _presenter.DiscardStaleText;
        _discardStale.Visible = _presenter.StaleCount > 0;
        _discardStale.Enabled = _presenter.CanDiscardStale;
        UseWaitCursor = _presenter.IsBusy;
    }

    public void ShowWarning(string message, string title) => ModernDialog.Warning(this, message, title);

    public void ShowInfo(string message, string title) => ModernDialog.Info(this, message, title);

    public bool Confirm(string message, string title, string confirmText, bool danger = false) =>
        ModernDialog.Confirm(this, message, title, confirmText, "Giữ lại", danger: danger);

    public void ToastSuccess(string message, string? title = null) => Toaster.Success(this, message, title);

    public void ToastError(string message, string? title = null) => Toaster.Error(this, message, title);
}
