using GroceryPOS.Application.Inventory;
using GroceryPOS.Presentation.Inventory;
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

namespace GroceryPOS.App.Forms.Inventory;

/// <summary>
/// Phiếu kiểm kê: scan items on the shelf (each scan +1, <c>12*mã</c> +12) or pick a category / all products and type
/// the counted quantity line by line (Enter moves to the next uncounted product). KPI cards for progress, shortage,
/// surplus and net variance; a Tất cả / Chưa đếm / Lệch / Khớp filter; "Hoàn tất kiểm kê" (F9) applies the counted lines
/// only. Passive MVP view of <see cref="StockCountPresenter"/>, laid out with docking, wrapping rows and a
/// <see cref="FormStack"/> side panel, so a long product name or a large Windows text size never cuts anything off
/// (layout pass 2).
/// </summary>
internal sealed class StockCountForm : Form, IStockCountView
{
    private readonly StockCountPresenter _presenter;
    private readonly ModernTextBox _scan;
    private readonly ModernComboBox _category;
    private readonly StatCard _progress;
    private readonly StatCard _shortage;
    private readonly StatCard _surplus;
    private readonly StatCard _net;
    private readonly FormNote _status;
    private readonly ModernSegmentedControl _filter;
    private readonly ModernDataGrid _grid;
    private readonly FormNote _selectedName;
    private readonly FormNote _selectedDetail;
    private readonly FormNote _countedCaption;
    private readonly ModernNumericBox _counted;
    private readonly FormNote _selectedPreview;
    private readonly ModernButton _apply;
    private readonly ModernButton _clear;
    private readonly ModernButton _remove;
    private readonly ModernButton _matchRest;
    private readonly ModernButton _dropRest;
    private readonly ModernButton _copy;
    private readonly ModernTextBox _note;
    private readonly ModernButton _complete;
    private bool _rendering;
    private int _shownRevision = -1;

    public StockCountForm(StockCountPresenter presenter)
    {
        _presenter = presenter;
        Text = StockCountPresenter.Title;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ClientSize = new Size(1200, 740);
        MinimumSize = new Size(860, 600);
        Padding = new Padding(20, 16, 20, 16);
        KeyPreview = true;

        // ---- Top: scan + add (wraps on a narrow window) --------------------------------------------
        _scan = new ModernTextBox
        {
            Width = 360,
            IconGlyph = Glyphs.Barcode,
            PlaceholderText = "Quét mã vạch / nhập mã SP (12*mã = 12 cái) – F2",
            ReserveMessageSpace = false,
            Margin = new Padding(0, 0, 16, 8),
        };
        _scan.EnterPressed += (_, _) =>
        {
            var text = _scan.Text;
            _scan.Clear();
            _presenter.Scan(text);
        };
        _category = new ModernComboBox
        {
            Width = 240,
            DropDownStyle = ComboBoxStyle.DropDownList,
            ReserveMessageSpace = false,
            DisplayMember = nameof(StockCountCategoryOption.Name),
            ValueMember = nameof(StockCountCategoryOption.Id),
            DataSource = presenter.Categories.ToList(),
            Margin = new Padding(0, 0, 8, 8),
        };
        var addCategory = Button("Thêm cả nhóm", ButtonVariant.Secondary, () => _presenter.AddCategory(_category.SelectedValue as int?));
        var addAll = Button("Thêm tất cả SP", ButtonVariant.Secondary, _presenter.AddAll);
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        top.Controls.AddRange([_scan, _category, addCategory, addAll]);

        // ---- KPI cards + status ----------------------------------------------------------------------
        _progress = Stat("Đã đếm", Glyphs.Completed);
        _shortage = Stat("Giá trị thiếu", Glyphs.Warning);
        _surplus = Stat("Giá trị thừa", Glyphs.Add);
        _net = Stat("Chênh lệch ròng", Glyphs.Calculator);
        var stats = new StatCardRow { Padding = new Padding(0, 4, 0, 8) };
        stats.AddCards(_progress, _shortage, _surplus, _net);
        _status = new FormNote { Dock = DockStyle.Top, Tone = NoteTone.Muted };
        var statusGap = new Panel { Dock = DockStyle.Top, Height = 8 };

        // ---- Grid with the filter in its toolbar -----------------------------------------------------
        _filter = new ModernSegmentedControl { Margin = new Padding(0, 0, 8, 0) };
        _filter.SetItems(presenter.FilterNames);
        _filter.SelectedIndexChanged += (_, _) =>
        {
            if (!_rendering && _filter.SelectedIndex >= 0)
            {
                _presenter.SetFilter((StockCountFilter)_filter.SelectedIndex);
            }
        };
        _grid = new ModernDataGrid { Dock = DockStyle.Fill, PageSize = 100, SearchPlaceholder = "Tìm mã, tên, nhóm…" };
        _grid.ToolbarItems.Controls.Add(_filter);
        _grid.AddTextColumn(nameof(StockCountSheetLine.ProductCode), "Mã SP", width: 100);
        _grid.AddTextColumn(nameof(StockCountSheetLine.ProductName), "Tên sản phẩm");
        _grid.AddTextColumn(nameof(StockCountSheetLine.CategoryName), "Nhóm", width: 130);
        _grid.AddTextColumn(nameof(StockCountSheetLine.Unit), "ĐVT", width: 60);
        _grid.AddNumberColumn(nameof(StockCountSheetLine.Recorded), "Tồn sổ sách", width: 100, decimals: 3);
        _grid.AddNumberColumn(nameof(StockCountSheetLine.Counted), "Thực tế", width: 90, decimals: 3);
        _grid.AddNumberColumn(nameof(StockCountSheetLine.Variance), "Chênh lệch", width: 95, decimals: 3);
        _grid.AddMoneyColumn(nameof(StockCountSheetLine.VarianceValue), "Giá trị lệch", width: 120);
        _grid.AddTextColumn(nameof(StockCountSheetLine.StatusName), "Trạng thái", width: 90);
        _grid.SelectionChanged += (_, _) =>
        {
            if (!_rendering)
            {
                _presenter.Select(_grid.GetSelected<StockCountSheetLine>());
            }
        };
        _grid.RowActivated += (_, _) => FocusCounted();
        _grid.InnerGrid.CellFormatting += OnCellFormatting;

        // ---- Right: line editor + sheet actions, stacked so wrapped names push the rest down --------
        var side = new FormStack { Gap = 6 };
        _selectedName = side.Add(new FormNote { FontRole = FontRole.Subtitle, TextStyle = FontStyle.Bold });
        _selectedDetail = side.Add(new FormNote { Tone = NoteTone.Muted }, gapBefore: 2);
        _countedCaption = side.Add(new FormNote(), gapBefore: 12);
        _counted = side.Add(new ModernNumericBox { DecimalPlaces = 3, Minimum = 0, Maximum = 1_000_000, AllowEmpty = true }, gapBefore: 2);
        _counted.EnterPressed += (_, _) => _presenter.ApplyCounted(moveNext: true);
        _selectedPreview = side.Add(new FormNote { MinLines = 1 }, gapBefore: 2);
        _apply = side.Add(SideButton("Ghi số lượng (Enter)", ButtonVariant.Primary, () => _presenter.ApplyCounted(moveNext: false)), gapBefore: 8);
        _clear = side.Add(SideButton("Xóa số đếm", ButtonVariant.Ghost, _presenter.ClearSelected));
        _remove = side.Add(SideButton("Bỏ dòng này", ButtonVariant.Ghost, _presenter.RemoveSelected));
        side.Add(new FormNote { Text = "Cả phiếu", Tone = NoteTone.Muted, TextStyle = FontStyle.Bold }, gapBefore: 16);
        _matchRest = side.Add(SideButton("SP chưa đếm = sổ sách", ButtonVariant.Secondary, _presenter.MatchRest));
        _dropRest = side.Add(SideButton("Bỏ các SP chưa đếm", ButtonVariant.Secondary, _presenter.DropRest));
        _copy = side.Add(SideButton("Sao chép dòng lệch", ButtonVariant.Secondary, _presenter.CopyMismatches));
        _copy.IconGlyph = Glyphs.Copy;
        side.Dock = DockStyle.Top;
        var sideHost = new Panel { Dock = DockStyle.Right, Width = 300, Padding = new Padding(16, 0, 0, 0), AutoScroll = true };
        sideHost.Controls.Add(side);

        // ---- Bottom: note, complete, close ------------------------------------------------------------
        _note = new ModernTextBox
        {
            Dock = DockStyle.Fill,
            PlaceholderText = "Ghi chú phiếu kiểm kê (ví dụ: kiểm kê cuối tháng, quầy đồ uống)",
            MaxLength = 500,
            ReserveMessageSpace = false,
        };
        _note.InnerTextBox.TextChanged += (_, _) => _presenter.SetNote(_note.Text);
        _complete = new ModernButton { Text = "Hoàn tất kiểm kê (F9)", Variant = ButtonVariant.Primary, IconGlyph = Glyphs.Accept, Dock = DockStyle.Right, AutoFitWidth = true };
        _complete.Click += async (_, _) => await CompleteAsync();
        var close = new ModernButton { Text = "Đóng (Esc)", Variant = ButtonVariant.Ghost, Dock = DockStyle.Right, AutoFitWidth = true };
        close.Click += (_, _) => Close();
        CancelButton = close;
        var buttonGap = new Panel { Dock = DockStyle.Right, Width = 12 };
        var noteGap = new Panel { Dock = DockStyle.Right, Width = 16 };
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 56, Padding = new Padding(0, 12, 0, 0) };
        footer.Controls.Add(_note);
        footer.Controls.Add(noteGap);
        footer.Controls.Add(_complete);
        footer.Controls.Add(buttonGap);
        footer.Controls.Add(close);

        // Docked controls are laid out in reverse order of addition: the grid fills what the rest leaves.
        Controls.Add(_grid);
        Controls.Add(sideHost);
        Controls.Add(statusGap);
        Controls.Add(_status);
        Controls.Add(stats);
        Controls.Add(top);
        Controls.Add(footer);

        KeyDown += async (_, e) =>
        {
            switch (e.KeyCode)
            {
                case Keys.F9:
                    e.Handled = true;
                    await CompleteAsync();
                    break;
                case Keys.F2:
                    e.Handled = true;
                    _scan.Focus();
                    break;
            }
        };
        FormClosing += (_, e) =>
        {
            if (_presenter.IsBusy || !_presenter.CanClose())
            {
                e.Cancel = true;
            }
        };

        _presenter.Attach(this);
        Load += (_, _) =>
        {
            ThemeManager.Track(this);
            Render();
        };
        Shown += (_, _) => _scan.Focus();
    }

    public bool IsAlive => !IsDisposed && !Disposing && IsHandleCreated;

    public void Render()
    {
        var p = _presenter;
        _rendering = true;
        try
        {
            _filter.SetItems(p.FilterNames, (int)p.Filter);
            _filter.Size = _filter.GetPreferredSize(Size.Empty);
            if (_shownRevision != p.Revision)
            {
                // Rebind only when lines, counts or the filter changed: moving the selection keeps scroll and search.
                _shownRevision = p.Revision;
                _grid.EmptyText = p.EmptyText;
                _grid.SetItems(p.VisibleLines);
            }

            if (p.Selected is { } selected)
            {
                _grid.SelectItem(selected);
            }

            _selectedName.Text = p.SelectedHeading;
            _selectedDetail.Text = p.SelectedDetail;
            _countedCaption.Text = p.CountedCaption;
            _counted.Enabled = p.CanEditSelected;
            _counted.SuffixText = p.Selected?.Unit ?? string.Empty;
            _counted.Value = p.Selected?.Counted;
            var (preview, previewTone) = p.SelectedPreview;
            _selectedPreview.Set(preview, previewTone.ToNoteTone());
        }
        finally
        {
            _rendering = false;
        }

        Show(_progress, p.Progress);
        Show(_shortage, p.Shortage);
        Show(_surplus, p.Surplus);
        Show(_net, p.Net);
        var (text, tone) = p.Status;
        _status.Set(text, tone.ToNoteTone());

        _apply.Enabled = p.CanEditSelected;
        _clear.Enabled = p.CanEditSelected && p.Selected?.IsCounted == true;
        _remove.Enabled = p.CanEditSelected;
        _matchRest.Enabled = p.CanMatchRest;
        _dropRest.Enabled = p.CanDropRest;
        _copy.Enabled = p.CanCopy;
        _complete.Enabled = p.CanComplete;
        UseWaitCursor = p.IsBusy;
    }

    public decimal? CommitCounted()
    {
        _counted.Commit();
        return _counted.Value;
    }

    public void ShowCountedError(string? message)
    {
        if (message is null)
        {
            _counted.ClearValidation();
        }
        else
        {
            _counted.SetError(message);
        }
    }

    public void FocusCounted()
    {
        if (_counted.Enabled)
        {
            _counted.Focus();
            _counted.SelectAll();
        }
    }

    public void FocusScan() => _scan.Focus();

    public void Beep() => System.Media.SystemSounds.Beep.Play();

    public bool CopyToClipboard(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (System.Runtime.InteropServices.ExternalException ex)
        {
            Toaster.Error(this, $"Không sao chép được: {ex.Message}");
            return false;
        }
    }

    private async Task CompleteAsync()
    {
        if (await _presenter.CompleteAsync() && IsAlive)
        {
            DialogResult = DialogResult.OK;
        }
    }

    private static ModernButton Button(string text, ButtonVariant variant, Action onClick)
    {
        var button = new ModernButton { Text = text, Variant = variant, AutoFitWidth = true, Height = 40, Margin = new Padding(0, 0, 8, 8) };
        button.Click += (_, _) => onClick();
        return button;
    }

    /// <summary>A side-panel button: stretched to the panel width by the stack, so it does not fit itself to its caption.</summary>
    private static ModernButton SideButton(string text, ButtonVariant variant, Action onClick)
    {
        var button = Button(text, variant, onClick);
        button.AutoFitWidth = false;
        return button;
    }

    private static StatCard Stat(string caption, string glyph) => new()
    {
        Caption = caption,
        Glyph = glyph,
        Accent = BadgeKind.Neutral,
        Value = "–",
        Margin = new Padding(0, 0, 16, 0),
    };

    private static void Show(StatCard card, StockCountStat stat)
    {
        card.Value = stat.Value;
        card.Note = stat.Note;
        card.Accent = stat.Tone is Tone.Normal or Tone.Muted ? BadgeKind.Neutral : stat.Tone.ToBadgeKind();
    }

    private void OnCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || _grid.InnerGrid.Rows[e.RowIndex].Tag is not StockCountSheetLine line || e.CellStyle is not { } style)
        {
            return;
        }

        var property = _grid.Columns[e.ColumnIndex].DataPropertyName;
        if (property is not (nameof(StockCountSheetLine.Variance) or nameof(StockCountSheetLine.VarianceValue) or nameof(StockCountSheetLine.StatusName)))
        {
            return;
        }

        var colors = ThemeManager.Current.Colors;
        style.ForeColor = line.Variance switch
        {
            null => colors.TextMuted,
            < 0 => colors.Danger,
            > 0 => colors.Warning,
            _ => colors.Success,
        };
    }

    public void ShowWarning(string message, string title) => ModernDialog.Warning(this, message, title);

    public void ShowInfo(string message, string title) => ModernDialog.Info(this, message, title);

    public bool Confirm(string message, string title, string confirmText, bool danger = false) =>
        ModernDialog.Confirm(this, message, title, confirmText, danger: danger);

    public void ToastSuccess(string message, string? title = null) => Toaster.Success(this, message, title);

    public void ToastError(string message, string? title = null) => Toaster.Error(this, message, title);
}
