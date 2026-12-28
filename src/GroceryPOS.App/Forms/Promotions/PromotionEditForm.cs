using System.Globalization;
using GroceryPOS.Application.Catalog;
using GroceryPOS.Domain.Promotions;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Promotions;
using GroceryPOS.UI.Controls.Buttons;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Grids;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Inputs;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms.Promotions;

/// <summary>
/// Add / edit / copy / view one promotion – passive MVP view of <see cref="PromotionEditPresenter"/>: name, dates,
/// weekdays, optional daily hours, the products (a read-only grid with an editor for the selected row: price for
/// giá khuyến mãi, quantity for mua / tặng / combo), the combo price, a live summary and a note.
/// F3 adds a product, Del removes the selected row, Ctrl+S saves.
/// </summary>
internal sealed class PromotionEditForm : BaseEditDialog, IPromotionEditView
{
    private static readonly (PromotionDays Day, string Text)[] WeekDays =
    [
        (PromotionDays.Monday, "T2"),
        (PromotionDays.Tuesday, "T3"),
        (PromotionDays.Wednesday, "T4"),
        (PromotionDays.Thursday, "T5"),
        (PromotionDays.Friday, "T6"),
        (PromotionDays.Saturday, "T7"),
        (PromotionDays.Sunday, "CN"),
    ];

    private readonly PromotionEditPresenter _presenter;
    private readonly ModernTextBox _name;
    private readonly ModernDatePicker _start;
    private readonly ModernDatePicker _end;
    private readonly List<(PromotionDays Day, CheckBox Box)> _days = new();
    private readonly CheckBox _useHours;
    private readonly ModernTextBox _startTime;
    private readonly ModernTextBox _endTime;
    private readonly ModernDataGrid _grid;
    private readonly Label _lineCaption;
    private readonly ModernNumericBox _lineQuantity;
    private readonly ModernCurrencyBox _linePrice;
    private readonly ModernCurrencyBox? _comboPrice;
    private readonly FormNote _summary;
    private readonly ModernTextBox _note;
    private readonly FlowLayoutPanel _dayPanel;
    private bool _rendering;

    public PromotionEditForm(PromotionEditPresenter presenter)
        : base(presenter.Title, columns: 2, contentWidth: 780)
    {
        _presenter = presenter;
        var readOnly = presenter.IsReadOnly;
        var type = presenter.Type;
        AcceptButton = null; // Enter in the line editor or a scanned barcode must not save the dialog

        AddNote(presenter.Header, NoteTone.Muted);
        _name = AddField("Tên chương trình", new ModernTextBox
        {
            Text = presenter.InitialName,
            MaxLength = Promotion.NameMaxLength,
            PlaceholderText = "Ví dụ: Giờ vàng sữa tươi, Mua 2 tặng 1 Coca",
            ReadOnly = readOnly,
        }, fullWidth: true);
        _start = AddField("Từ ngày", new ModernDatePicker { Date = presenter.InitialStartDate, Enabled = !readOnly }, trackAs: "start");
        _end = AddField("Đến ngày (hết ngày này)", new ModernDatePicker { Date = presenter.InitialEndDate, Enabled = !readOnly }, trackAs: "end");

        _dayPanel = new FlowLayoutPanel { Height = 32, WrapContents = false, Margin = Padding.Empty };
        var initialDays = presenter.InitialDays;
        foreach (var (day, text) in WeekDays)
        {
            var box = new CheckBox
            {
                Text = text,
                AutoSize = true,
                Checked = initialDays != PromotionDays.Every && initialDays.HasFlag(day),
                Enabled = !readOnly,
                Margin = new Padding(0, 6, 12, 0),
            };
            _days.Add((day, box));
            _dayPanel.Controls.Add(box);
        }

        _dayPanel.Controls.Add(new Label { Text = "Không chọn thứ nào = áp dụng mọi ngày.", AutoSize = true, Margin = new Padding(8, 8, 0, 0) });
        AddField("Áp dụng vào các thứ", _dayPanel, fullWidth: true, track: false);
        Changes.Track("days", () => ((int)((IPromotionEditView)this).Days).ToString(CultureInfo.InvariantCulture));

        _useHours = AddField(null, new CheckBox
        {
            Text = "Chỉ áp dụng trong khung giờ mỗi ngày (ví dụ giờ vàng 17:00 – 19:00)",
            AutoSize = true,
            Checked = presenter.InitialUseTimeWindow,
            Enabled = !readOnly,
        }, fullWidth: true, trackAs: "hours");
        _startTime = AddField("Từ giờ", new ModernTextBox { Text = presenter.InitialStartTime, PlaceholderText = "17:00", MaxLength = 5, ReadOnly = readOnly }, trackAs: "from");
        _endTime = AddField("Đến giờ (không tính phút này)", new ModernTextBox { Text = presenter.InitialEndTime, PlaceholderText = "19:00", MaxLength = 5, ReadOnly = readOnly }, trackAs: "to");
        _useHours.CheckedChanged += (_, _) => UpdateHourBoxes();
        UpdateHourBoxes();

        // ---- products -----------------------------------------------------------------------------------
        var toolbar = new FlowLayoutPanel { Height = 44, WrapContents = false, Margin = Padding.Empty };
        if (!readOnly)
        {
            if (type == PromotionType.BuyXGetY)
            {
                toolbar.Controls.Add(ToolbarButton("Chọn SP mua", Glyphs.Cart, ButtonVariant.Primary, () => _presenter.PickRoleProductAsync(PromotionItemRole.Buy)));
                toolbar.Controls.Add(ToolbarButton("Chọn SP tặng", Glyphs.Add, ButtonVariant.Secondary, () => _presenter.PickRoleProductAsync(PromotionItemRole.Gift)));
                toolbar.Controls.Add(ToolbarButton("Tặng chính sản phẩm này", Glyphs.Copy, ButtonVariant.Ghost, () =>
                {
                    _presenter.GiftSameAsBuy();
                    return Task.CompletedTask;
                }));
            }
            else
            {
                toolbar.Controls.Add(ToolbarButton("Thêm sản phẩm (F3)", Glyphs.Add, ButtonVariant.Primary, _presenter.AddProductAsync));
                toolbar.Controls.Add(ToolbarButton("Bỏ dòng (Del)", Glyphs.Delete, ButtonVariant.Ghost, () =>
                {
                    RemoveSelected();
                    return Task.CompletedTask;
                }));
                if (type == PromotionType.SpecialPrice)
                {
                    var percent = new ModernNumericBox { Width = 110, DecimalPlaces = 1, Minimum = 0, Maximum = 99, SuffixText = "%", PlaceholderText = "10", ReserveMessageSpace = false, Margin = new Padding(16, 2, 0, 0) };
                    toolbar.Controls.Add(percent);
                    toolbar.Controls.Add(ToolbarButton("Giảm % cho tất cả", Glyphs.Calculator, ButtonVariant.Secondary, () =>
                    {
                        percent.Commit();
                        _presenter.ApplyPercent(percent.ValueOrZero);
                        return Task.CompletedTask;
                    }));
                }
            }

            AddField(null, toolbar, fullWidth: true, track: false);
        }

        _grid = new ModernDataGrid { Height = 230, ShowSearch = false, ShowPager = false, PageSize = Promotion.MaxItems, EmptyText = "Chưa có sản phẩm nào." };
        _grid.AddTextColumn(nameof(PromotionLine.ProductCode), "Mã", width: 90);
        _grid.AddTextColumn(nameof(PromotionLine.ProductName), "Tên sản phẩm");
        _grid.AddTextColumn(nameof(PromotionLine.Unit), "ĐVT", width: 60);
        if (type == PromotionType.BuyXGetY)
        {
            _grid.AddTextColumn(nameof(PromotionLine.RoleName), "Vai trò", width: 80);
        }

        if (type != PromotionType.SpecialPrice)
        {
            _grid.AddNumberColumn(nameof(PromotionLine.Quantity), "Số lượng", width: 80);
        }

        _grid.AddMoneyColumn(nameof(PromotionLine.CostPrice), "Giá vốn", width: 100);
        _grid.AddMoneyColumn(nameof(PromotionLine.RegularPrice), "Giá bán", width: 100);
        if (type == PromotionType.SpecialPrice)
        {
            _grid.AddMoneyColumn(nameof(PromotionLine.Price), "Giá KM", width: 100);
            _grid.AddNumberColumn(nameof(PromotionLine.SavingPercent), "Giảm %", width: 70, decimals: 1);
        }

        _grid.SelectionChanged += (_, _) => RenderSelected();
        _grid.InnerGrid.CellFormatting += OnCellFormatting;
        _grid.InnerGrid.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete && !readOnly && type != PromotionType.BuyXGetY)
            {
                RemoveSelected();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Enter)
            {
                FocusLineEditor();
                e.Handled = true;
            }
        };
        AddField(null, _grid, fullWidth: true, track: false);

        // ---- editor of the selected row ----------------------------------------------------------------
        var editor = new FlowLayoutPanel { Height = 44, WrapContents = false, Margin = Padding.Empty };
        _lineCaption = new Label { AutoSize = false, Width = 380, Height = 36, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
        _lineQuantity = new ModernNumericBox { Width = 140, DecimalPlaces = 0, Minimum = 0, Maximum = Promotion.MaxQuantity, ReserveMessageSpace = false, Visible = type != PromotionType.SpecialPrice };
        _linePrice = new ModernCurrencyBox { Width = 170, ReserveMessageSpace = false, PlaceholderText = "Giá khuyến mãi", Visible = type == PromotionType.SpecialPrice, Increment = 500 };
        _lineQuantity.ValueChanged += (_, _) => CommitLine();
        _linePrice.ValueChanged += (_, _) => CommitLine();
        foreach (var box in new ModernNumericBox[] { _lineQuantity, _linePrice })
        {
            box.InnerTextBox.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    box.Commit();
                    _grid.InnerGrid.Focus(); // back to the list, ↓ to the next product
                    e.SuppressKeyPress = true;
                }
            };
        }

        editor.Controls.AddRange([_lineCaption, _lineQuantity, _linePrice]);
        if (!readOnly)
        {
            AddField(null, editor, fullWidth: true, track: false);
        }

        if (type == PromotionType.ComboPrice)
        {
            _comboPrice = AddField("Giá combo (cả bộ)", new ModernCurrencyBox { Value = presenter.InitialComboPrice, ReadOnly = readOnly }, trackAs: "combo");
            _comboPrice.ValueChanged += (_, _) => _presenter.RefreshSummary();
        }

        _summary = AddNote(null, NoteTone.Muted, minLines: 2);
        _note = AddField("Ghi chú", new ModernTextBox { Text = presenter.InitialNote, PlaceholderText = "Không bắt buộc (vd: NCC hỗ trợ, theo tờ rơi tháng 1)", ReadOnly = readOnly }, fullWidth: true);
        Changes.Track("lines", () => string.Join("|", _presenter.Lines.Select(l =>
            string.Create(CultureInfo.InvariantCulture, $"{l.ProductId};{l.Role};{l.Quantity};{l.Price}"))));

        if (readOnly)
        {
            ShowSaveButton = false;
            CancelText = "Đóng";
        }
        else if (!presenter.IsNew)
        {
            SaveText = "Lưu thay đổi";
        }

        _presenter.Attach(this);
        Load += (_, _) =>
        {
            ((IPromotionEditView)this).RenderLines(_presenter.Lines.Count > 0 ? 0 : null);
            _presenter.RefreshSummary();
        };
    }

    string IPromotionEditView.PromotionName => _name.Text;

    DateOnly? IPromotionEditView.StartDate => _start.Date;

    DateOnly? IPromotionEditView.EndDate => _end.Date;

    PromotionDays IPromotionEditView.Days =>
        _days.Where(d => d.Box.Checked).Aggregate(PromotionDays.Every, (all, d) => all | d.Day);

    bool IPromotionEditView.UseTimeWindow => _useHours.Checked;

    string IPromotionEditView.StartTimeText => _startTime.Text;

    string IPromotionEditView.EndTimeText => _endTime.Text;

    decimal? IPromotionEditView.ComboPrice
    {
        get
        {
            _comboPrice?.Commit();
            return _comboPrice?.Value;
        }
    }

    string IPromotionEditView.Note => _note.Text;

    bool IView.IsAlive => IsAlive;

    private int SelectedIndex => _grid.GetSelected<PromotionLine>() is { } line ? IndexOf(line) : -1;

    void IPromotionEditView.RenderLines(int? select)
    {
        var keep = select is { } index && index >= 0 && index < _presenter.Lines.Count
            ? _presenter.Lines[index]
            : SelectedIndex is var current && current >= 0 && current < _presenter.Lines.Count ? _presenter.Lines[current] : null;
        _rendering = true;
        try
        {
            _grid.SetItems(_presenter.Lines);
            if (keep is not null)
            {
                _grid.SelectItem(keep);
            }
        }
        finally
        {
            _rendering = false;
        }

        RenderSelected();
    }

    void IPromotionEditView.RenderSummary(string text, Tone tone) => _summary.Set(text, tone.ToNoteTone());

    void IPromotionEditView.FocusField(PromotionField field)
    {
        Control target = field switch
        {
            PromotionField.StartDate => _start,
            PromotionField.EndDate => _end,
            PromotionField.Days => _days[0].Box,
            PromotionField.StartTime => _startTime,
            PromotionField.EndTime => _endTime,
            PromotionField.ComboPrice => (Control?)_comboPrice ?? _grid,
            PromotionField.Note => _note,
            PromotionField.Lines => _grid.InnerGrid,
            _ => _name,
        };
        if (field == PromotionField.Lines && SelectedIndex >= 0)
        {
            FocusLineEditor();
            return;
        }

        target.Focus();
    }

    ProductListItem? IPromotionEditView.PickProduct(IReadOnlyList<ProductListItem> catalog, string title)
    {
        using var picker = new PromotionProductPicker(catalog, title);
        return picker.ShowDialog(this) == DialogResult.OK ? picker.SelectedProduct : null;
    }

    protected override Task<string?> SaveAsync()
    {
        _lineQuantity.Commit(); // Ctrl+S while still typing in the line editor
        _linePrice.Commit();
        _comboPrice?.Commit();
        return _presenter.SaveAsync();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.F3 && !_presenter.IsReadOnly)
        {
            _ = _presenter.Type == PromotionType.BuyXGetY
                ? _presenter.PickRoleProductAsync(PromotionItemRole.Buy)
                : _presenter.AddProductAsync();
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    private ModernButton ToolbarButton(string text, string glyph, ButtonVariant variant, Func<Task> action)
    {
        var button = new ModernButton { Text = text, IconGlyph = glyph, Variant = variant, Margin = new Padding(0, 2, 8, 0) };
        button.Click += async (_, _) =>
        {
            try
            {
                await action();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ToastError(ex.Message, Text);
            }
        };
        return button;
    }

    private int IndexOf(PromotionLine line)
    {
        for (var i = 0; i < _presenter.Lines.Count; i++)
        {
            if (ReferenceEquals(_presenter.Lines[i], line) || _presenter.Lines[i] == line)
            {
                return i;
            }
        }

        return -1;
    }

    private void RenderSelected()
    {
        if (_rendering)
        {
            return;
        }

        var index = SelectedIndex;
        var line = index >= 0 ? _presenter.Lines[index] : null;
        _rendering = true;
        try
        {
            _lineCaption.Text = line is null
                ? "Chọn một dòng để sửa."
                : line.Role == PromotionItemRole.Discounted
                    ? $"Giá KM của {line.ProductName} (/{line.Unit}):"
                    : $"Số lượng {line.RoleName.ToLowerInvariant()} – {line.ProductName} ({line.Unit}):";
            _lineQuantity.Enabled = _linePrice.Enabled = line is not null && !_presenter.IsReadOnly;
            if (!_lineQuantity.ContainsFocus)
            {
                _lineQuantity.Value = line?.Quantity; // not while the user is typing in it
            }

            if (!_linePrice.ContainsFocus)
            {
                _linePrice.Value = line?.Price;
            }
        }
        finally
        {
            _rendering = false;
        }
    }

    private void CommitLine()
    {
        if (_rendering || SelectedIndex is var index && index < 0)
        {
            return;
        }

        _presenter.UpdateLine(index, (int)_lineQuantity.ValueOrZero, _linePrice.Value);
    }

    private void FocusLineEditor()
    {
        if (_presenter.IsReadOnly)
        {
            return;
        }

        var box = _presenter.Type == PromotionType.SpecialPrice ? (ModernNumericBox)_linePrice : _lineQuantity;
        box.Focus();
        box.InnerTextBox.SelectAll();
    }

    private void RemoveSelected()
    {
        if (SelectedIndex is var index && index >= 0)
        {
            _presenter.RemoveLine(index);
        }
    }

    private void UpdateHourBoxes()
    {
        var on = _useHours.Checked && !_presenter.IsReadOnly;
        _startTime.Enabled = _endTime.Enabled = on;
    }

    private void OnCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || _grid.InnerGrid.Rows[e.RowIndex].Tag is not PromotionLine line || e.CellStyle is not { } style)
        {
            return;
        }

        if (line.Tone != Tone.Normal)
        {
            style.ForeColor = line.Tone.ToColor(ThemeManager.Current.Colors, style.ForeColor);
        }
    }

    void IView.ShowWarning(string message, string title) => ShowWarning(message, title);

    void IView.ShowInfo(string message, string title) => ShowInfo(message, title);

    bool IView.Confirm(string message, string title, string confirmText, bool danger) =>
        Confirm(message, title, confirmText, danger: danger);

    void IView.ToastSuccess(string message, string? title) => ToastSuccess(message, title);

    void IView.ToastError(string message, string? title) => ToastError(message, title);
}
