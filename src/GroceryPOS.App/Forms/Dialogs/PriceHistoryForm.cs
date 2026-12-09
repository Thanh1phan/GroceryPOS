using GroceryPOS.Presentation.Catalog;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.UI.Controls.Buttons;
using GroceryPOS.UI.Controls.Display;
using GroceryPOS.UI.Controls.Display.Core;
using GroceryPOS.UI.Controls.Feedback;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Grids;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Inputs;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms.Dialogs;

/// <summary>
/// Lịch sử giá of one product (manual edits and goods-receipt cost changes alike): quick periods, KPI cards for the
/// current prices and how they moved, and each change in ₫ / % with the margin it left. Passive MVP view of
/// <see cref="PriceHistoryPresenter"/>; laid out with docking and wrapping rows, so a long product name, a narrow
/// window or a large Windows text size never cuts anything off (layout pass 2).
/// </summary>
internal sealed class PriceHistoryForm : Form, IPriceHistoryView
{
    private readonly PriceHistoryPresenter _presenter;
    private readonly FormNote _heading;
    private readonly ModernSegmentedControl _period;
    private readonly ModernDatePicker _from;
    private readonly ModernDatePicker _to;
    private readonly StatCard _count;
    private readonly StatCard _sell;
    private readonly StatCard _cost;
    private readonly StatCard _margin;
    private readonly FormNote _status;
    private readonly ModernDataGrid _grid;
    private bool _rendering;

    public PriceHistoryForm(PriceHistoryPresenter presenter)
    {
        _presenter = presenter;
        Text = presenter.Title;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ClientSize = new Size(1120, 640);
        MinimumSize = new Size(720, 520);
        Padding = new Padding(20, 16, 20, 16);

        _heading = new FormNote { Dock = DockStyle.Top, FontRole = FontRole.Title, TextStyle = FontStyle.Bold, Text = presenter.Heading };

        _period = new ModernSegmentedControl { Margin = new Padding(0, 0, 16, 8) };
        _period.SetItems(PriceHistoryPresenter.PeriodNames, (int)presenter.Period);
        _period.Size = _period.GetPreferredSize(Size.Empty);
        _period.SelectedIndexChanged += async (_, _) =>
        {
            if (!_rendering && _period.SelectedIndex >= 0)
            {
                await _presenter.SelectPeriodAsync((PriceHistoryPeriod)_period.SelectedIndex);
            }
        };

        _from = new ModernDatePicker { Width = 150, AllowEmpty = true, Value = null, PlaceholderText = "Từ đầu", ReserveMessageSpace = false, Margin = new Padding(0, 0, 6, 8) };
        _to = new ModernDatePicker { Width = 150, AllowEmpty = true, Value = null, PlaceholderText = "Đến nay", ReserveMessageSpace = false, Margin = new Padding(0, 0, 0, 8) };
        _from.ValueChanged += async (_, _) => await RangeTypedAsync();
        _to.ValueChanged += async (_, _) => await RangeTypedAsync();

        var filter = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(0, 8, 0, 0) };
        filter.Controls.AddRange([
            _period,
            new Label { Text = "Từ ngày", AutoSize = true, Margin = new Padding(0, 10, 6, 0) }, _from,
            new Label { Text = "đến", AutoSize = true, Margin = new Padding(4, 10, 6, 0) }, _to,
        ]);

        _count = Stat("Số lần đổi giá", Glyphs.History);
        _sell = Stat("Giá bán hiện tại", Glyphs.Cart);
        _cost = Stat("Giá vốn hiện tại", Glyphs.Package);
        _margin = Stat("Lãi gộp hiện tại", Glyphs.Add);
        var stats = new StatCardRow { Padding = new Padding(0, 4, 0, 8) };
        stats.AddCards(_count, _sell, _cost, _margin);

        _status = new FormNote { Dock = DockStyle.Top, Tone = NoteTone.Muted, Text = "Đang tải…" };
        var statusGap = new Panel { Dock = DockStyle.Top, Height = 8 };

        _grid = new ModernDataGrid { Dock = DockStyle.Fill, ShowSearch = false, PageSize = 50, EmptyText = "Chưa có thay đổi giá nào." };
        _grid.AddDateColumn(nameof(PriceHistoryRow.ChangedAt), "Thời gian", width: 130, withTime: true, searchable: false);
        _grid.AddMoneyColumn(nameof(PriceHistoryRow.OldCostPrice), "Giá vốn cũ", width: 100);
        _grid.AddMoneyColumn(nameof(PriceHistoryRow.NewCostPrice), "Giá vốn mới", width: 100);
        _grid.AddTextColumn(nameof(PriceHistoryRow.CostChange), "Thay đổi vốn", width: 140, searchable: false);
        _grid.AddMoneyColumn(nameof(PriceHistoryRow.OldSellPrice), "Giá bán cũ", width: 100);
        _grid.AddMoneyColumn(nameof(PriceHistoryRow.NewSellPrice), "Giá bán mới", width: 100);
        _grid.AddTextColumn(nameof(PriceHistoryRow.SellChange), "Thay đổi bán", width: 140, searchable: false);
        _grid.AddTextColumn(nameof(PriceHistoryRow.Margin), "Lãi gộp", width: 80, searchable: false);
        _grid.AddTextColumn(nameof(PriceHistoryRow.ChangedBy), "Người đổi", width: 100, searchable: false);
        _grid.AddTextColumn(nameof(PriceHistoryRow.Source), "Nguồn", width: 100, searchable: false);
        _grid.AddTextColumn(nameof(PriceHistoryRow.Note), "Ghi chú", searchable: false);
        _grid.InnerGrid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || _grid.InnerGrid.Rows[e.RowIndex].DataBoundItem is not PriceHistoryRow row)
            {
                return;
            }

            var colors = ThemeManager.Current.Colors;
            switch (_grid.InnerGrid.Columns[e.ColumnIndex].DataPropertyName)
            {
                case nameof(PriceHistoryRow.Margin) when row.MarginTone is Tone.Danger or Tone.Warning:
                    e.CellStyle!.ForeColor = row.MarginTone == Tone.Danger ? colors.Danger : colors.Warning;
                    break;
                case nameof(PriceHistoryRow.SellChange) or nameof(PriceHistoryRow.CostChange) when e.Value is "–":
                    e.CellStyle!.ForeColor = colors.TextSecondary;
                    break;
            }
        };

        var close = new ModernButton { Text = "Đóng (Esc)", Variant = ButtonVariant.Secondary, Dock = DockStyle.Right, AutoFitWidth = true, DialogResult = DialogResult.Cancel };
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(0, 12, 0, 0) };
        footer.Controls.Add(close);
        CancelButton = close;

        // Docked controls are laid out in reverse order of addition: the grid fills what the top rows leave.
        Controls.Add(_grid);
        Controls.Add(statusGap);
        Controls.Add(_status);
        Controls.Add(stats);
        Controls.Add(filter);
        Controls.Add(_heading);
        Controls.Add(footer);

        _presenter.Attach(this);
        Load += async (_, _) =>
        {
            ThemeManager.Track(this);
            _period.Size = _period.GetPreferredSize(Size.Empty);
            await _presenter.LoadAsync();
        };
    }

    public bool IsAlive => !IsDisposed && !Disposing && IsHandleCreated;

    public void Render()
    {
        _rendering = true;
        try
        {
            _period.SelectedIndex = (int)_presenter.Period;
            if (_from.Value != _presenter.From)
            {
                _from.Value = _presenter.From;
            }

            if (_to.Value != _presenter.To)
            {
                _to.Value = _presenter.To;
            }
        }
        finally
        {
            _rendering = false;
        }

        if (_presenter.DateError is { } error)
        {
            _to.SetError(error);
        }
        else
        {
            _to.ClearValidation();
        }

        Show(_count, _presenter.Count);
        Show(_sell, _presenter.SellPrice);
        Show(_cost, _presenter.CostPrice);
        Show(_margin, _presenter.Margin);

        var (text, tone) = _presenter.Status;
        _status.Set(text, tone.ToNoteTone());
        if (!_presenter.IsLoading)
        {
            _grid.EmptyText = text;
            _grid.SetItems(_presenter.Rows.ToList());
        }

        UseWaitCursor = _presenter.IsLoading;
    }

    private async Task RangeTypedAsync()
    {
        if (!_rendering)
        {
            await _presenter.SetRangeAsync(_from.Value, _to.Value);
        }
    }

    private static StatCard Stat(string caption, string glyph) => new()
    {
        Caption = caption,
        Glyph = glyph,
        Accent = BadgeKind.Neutral,
        Value = "–",
        Margin = new Padding(0, 0, 16, 0),
    };

    private static void Show(StatCard card, PriceHistoryStat stat)
    {
        card.Value = stat.Value;
        card.Note = stat.Note;
        card.Accent = stat.Tone is Tone.Normal or Tone.Muted ? BadgeKind.Neutral : stat.Tone.ToBadgeKind();
    }

    public void ShowWarning(string message, string title) => ModernDialog.Warning(this, message, title);

    public void ShowInfo(string message, string title) => ModernDialog.Info(this, message, title);

    public bool Confirm(string message, string title, string confirmText, bool danger = false) =>
        ModernDialog.Confirm(this, message, title, confirmText, danger: danger);

    public void ToastSuccess(string message, string? title = null) => Toaster.Success(this, message, title);

    public void ToastError(string message, string? title = null) => Toaster.Error(this, message, title);
}
