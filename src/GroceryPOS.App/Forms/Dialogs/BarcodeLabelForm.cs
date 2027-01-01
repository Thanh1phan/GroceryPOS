using GroceryPOS.App.Forms.Pos;
using GroceryPOS.App.Preferences;
using GroceryPOS.Application.Catalog.Labels;
using GroceryPOS.Presentation.Catalog;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Sales;
using GroceryPOS.UI.Controls.Buttons;
using GroceryPOS.UI.Controls.Feedback;
using GroceryPOS.UI.Controls.Grids;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Inputs;
using GroceryPOS.UI.Controls.Theming;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.App.Forms.Dialogs;

/// <summary>
/// In tem mã vạch – passive MVP view of <see cref="BarcodeLabelPresenter"/>: scan or type to add products ("3*mã" = 3
/// labels, a name opens Tìm sản phẩm), "Hàng chưa có mã" adds every product without a barcode, copies per row,
/// A4 sheet or 40×30 roll (remembered on this machine), first slot on a partly used sheet, then Xem trước &amp; in.
/// </summary>
internal sealed class BarcodeLabelForm : Form, IBarcodeLabelView
{
    private readonly IServiceProvider _services;
    private readonly BarcodeLabelPresenter _presenter;
    private readonly ModernTextBox _input;
    private readonly ModernDataGrid _grid;
    private readonly ModernNumericBox _copies;
    private readonly ModernComboBox _paper;
    private readonly ModernNumericBox _start;
    private readonly ToneLabel _summary;
    private bool _rendering;

    public BarcodeLabelForm(IServiceProvider services, BarcodeLabelPresenter presenter)
    {
        _services = services;
        _presenter = presenter;
        Text = BarcodeLabelPresenter.Title;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;
        KeyPreview = true;
        ClientSize = new Size(1000, 620);
        MinimumSize = new Size(760, 480);
        Padding = new Padding(16);

        _input = new ModernTextBox
        {
            Width = 420,
            IconGlyph = Glyphs.Barcode,
            PlaceholderText = "Quét mã vạch, nhập mã hoặc tên (3*mã = 3 tem)…",
            ReserveMessageSpace = false,
            Margin = new Padding(0, 0, 8, 8),
        };
        _input.EnterPressed += async (_, _) => await AddTypedAsync();

        var add = Button("Thêm", Glyphs.Add, ButtonVariant.Secondary, 90);
        add.Click += async (_, _) => await AddTypedAsync();
        var withoutBarcode = Button("Hàng chưa có mã", Glyphs.List, ButtonVariant.Secondary, 160);
        withoutBarcode.Click += async (_, _) => await _presenter.AddWithoutBarcodeAsync();
        var assign = Button("Tạo mã nội bộ", Glyphs.Barcode, ButtonVariant.Secondary, 150);
        assign.Visible = presenter.CanAssign;
        assign.Click += async (_, _) => await _presenter.AssignBarcodesAsync();
        var fromStock = Button("Số tem = tồn kho", Glyphs.Package, ButtonVariant.Ghost, 150);
        fromStock.Click += (_, _) => _presenter.CopiesFromStock();

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        top.Controls.AddRange([_input, add, withoutBarcode, assign, fromStock]);

        _grid = new ModernDataGrid
        {
            Dock = DockStyle.Fill,
            ShowSearch = false,
            ShowPager = false,
            PageSize = LabelSheetPlanner.MaxLabelsPerJob,
            EmptyText = BarcodeLabelPresenter.EmptyList,
        };
        _grid.AddTextColumn(nameof(LabelLine.Name), "Tên sản phẩm");
        _grid.AddTextColumn(nameof(LabelLine.BarcodeText), "Mã vạch", width: 150);
        _grid.AddTextColumn(nameof(LabelLine.PriceText), "Giá bán", width: 110);
        _grid.AddNumberColumn(nameof(LabelLine.Copies), "Số tem", width: 80);
        _grid.AddTextColumn(nameof(LabelLine.Note), "Ghi chú", width: 250);
        _grid.InnerGrid.CellFormatting += OnCellFormatting;
        _grid.SelectionChanged += (_, _) => ShowSelectedCopies();
        _grid.InnerGrid.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete)
            {
                RemoveSelected();
                e.Handled = true;
            }
        };

        _copies = new ModernNumericBox
        {
            Width = 110,
            DecimalPlaces = 0,
            Minimum = 1,
            Maximum = LabelSheetPlanner.MaxCopiesPerProduct,
            Value = 1,
            ReserveMessageSpace = false,
            Margin = new Padding(0, 0, 8, 0),
        };
        _copies.ValueChanged += (_, _) =>
        {
            if (!_rendering && SelectedIndex() is int index && _copies.Value is decimal value)
            {
                _presenter.SetCopies(index, value);
            }
        };
        var remove = Button("Xóa dòng (Del)", Glyphs.Delete, ButtonVariant.Ghost, 130);
        remove.Click += (_, _) => RemoveSelected();
        var clear = Button("Xóa hết", null, ButtonVariant.Ghost, 90);
        clear.Click += (_, _) => _presenter.Clear();

        _paper = new ModernComboBox { Width = 230, ReserveMessageSpace = false, Margin = new Padding(16, 0, 8, 0) };
        _paper.Items.AddRange(LabelLayout.All.Select(l => (object)l.Name).ToArray());
        _paper.SelectedIndexChanged += (_, _) =>
        {
            if (!_rendering && _paper.SelectedIndex >= 0)
            {
                var paper = LabelLayout.All[_paper.SelectedIndex].Paper;
                _presenter.SetPaper(paper);
                UiPreferences.RememberLabelPaper(paper);
                UpdateStartBox();
            }
        };
        _start = new ModernNumericBox
        {
            Width = 90,
            DecimalPlaces = 0,
            Minimum = 1,
            Maximum = LabelLayout.A4.PerPage,
            Value = 1,
            ReserveMessageSpace = false,
        };
        _start.ValueChanged += (_, _) =>
        {
            if (!_rendering && _start.Value is decimal value)
            {
                _presenter.SetStartSlot((int)value - 1);
            }
        };

        var bottomRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, Padding = new Padding(0, 8, 0, 0) };
        bottomRow.Controls.AddRange([
            Caption("Số tem dòng chọn"), _copies, remove, clear,
            Caption("Giấy", 16), _paper,
            Caption("Bắt đầu từ ô"), _start,
        ]);

        _summary = new ToneLabel { Dock = DockStyle.Bottom, Height = 30, TextAlign = ContentAlignment.MiddleLeft, Tone = LabelTone.Muted };

        var preview = new ModernButton { Text = "Xem trước & in (Ctrl+P)", IconGlyph = Glyphs.Print, Variant = ButtonVariant.Primary, Dock = DockStyle.Right, Width = 220 };
        preview.Click += async (_, _) => await _presenter.PreviewAsync();
        var close = new ModernButton { Text = "Đóng (Esc)", Variant = ButtonVariant.Secondary, Dock = DockStyle.Right, Width = 120, DialogResult = DialogResult.Cancel };
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(0, 12, 0, 0) };
        footer.Controls.AddRange([preview, new Panel { Dock = DockStyle.Right, Width = 8 }, close]);

        CancelButton = close;
        Controls.Add(_grid);
        Controls.Add(top);
        Controls.Add(bottomRow);
        Controls.Add(_summary);
        Controls.Add(footer);

        _presenter.Attach(this);
        var savedPaper = UiPreferences.LabelPaper;
        _presenter.SetPaper(savedPaper);
        _rendering = true;
        _paper.SelectedIndex = LabelLayout.All.ToList().FindIndex(l => l.Paper == savedPaper);
        _rendering = false;
        UpdateStartBox();

        Load += async (_, _) =>
        {
            ThemeManager.Track(this);
            _input.Focus();
            await _presenter.LoadAsync();
        };
    }

    public bool IsAlive => !IsDisposed && !Disposing && IsHandleCreated;

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.P))
        {
            _ = _presenter.PreviewAsync();
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    private static ModernButton Button(string text, string? glyph, ButtonVariant variant, int width) => new()
    {
        Text = text,
        IconGlyph = glyph,
        Variant = variant,
        Size = new Size(width, 38),
        Margin = new Padding(0, 0, 8, 8),
    };

    private static Label Caption(string text, int left = 0) =>
        new() { Text = text, AutoSize = true, Margin = new Padding(left, 11, 6, 0) };

    private async Task AddTypedAsync()
    {
        var text = _input.Text;
        _input.Text = string.Empty;
        await _presenter.AddAsync(text);
        if (IsAlive)
        {
            _input.Focus();
        }
    }

    private int? SelectedIndex()
    {
        if (_grid.GetSelected<LabelLine>() is not { } line)
        {
            return null;
        }

        var index = _presenter.Lines.ToList().FindIndex(l => l.Product.Id == line.Product.Id);
        return index < 0 ? null : index;
    }

    private void RemoveSelected()
    {
        if (SelectedIndex() is int index)
        {
            _presenter.Remove(index);
        }
    }

    private void ShowSelectedCopies()
    {
        _rendering = true;
        try
        {
            var index = SelectedIndex();
            _copies.Enabled = index is not null;
            _copies.Value = index is int i ? _presenter.Lines[i].Copies : 1;
        }
        finally
        {
            _rendering = false;
        }
    }

    private void UpdateStartBox()
    {
        var sheet = _presenter.Layout.PerPage > 1;
        _rendering = true;
        _start.Enabled = sheet;
        _start.Maximum = Math.Max(1, _presenter.Layout.PerPage);
        _start.Value = _presenter.StartSlot + 1;
        _rendering = false;
    }

    private void OnCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.CellStyle is not { } style
            || _grid.InnerGrid.Rows[e.RowIndex].Tag is not LabelLine line
            || _grid.Columns[e.ColumnIndex].DataPropertyName is not (nameof(LabelLine.Note) or nameof(LabelLine.BarcodeText)))
        {
            return;
        }

        style.ForeColor = line.NoteTone.ToColor(ThemeManager.Current.Colors, style.ForeColor);
    }

    void IBarcodeLabelView.ShowLines(IReadOnlyList<LabelLine> lines, int? select)
    {
        var keep = select is null ? SelectedIndex() : select;
        _grid.SetItems(lines.ToList());
        if (keep is int index && lines.Count > 0)
        {
            _grid.SelectItem(lines[Math.Clamp(index, 0, lines.Count - 1)]);
        }

        ShowSelectedCopies();
    }

    void IBarcodeLabelView.ShowSummary(string text, Tone tone)
    {
        _summary.Text = text;
        _summary.Tone = tone.ToLabelTone();
    }

    ProductSearchPick? IBarcodeLabelView.SearchProduct(string term)
    {
        using var dialog = new PosProductSearchDialog(_services.GetRequiredService<ProductSearchPresenter>().For(term));
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.Selected : null;
    }

    void IBarcodeLabelView.ShowPrintPreview(LabelSheetPlan plan)
    {
        using var preview = new LabelPrintPreviewForm(plan);
        preview.ShowDialog(this);
    }

    public void ShowWarning(string message, string title) => ModernDialog.Warning(this, message, title);

    public void ShowInfo(string message, string title) => ModernDialog.Info(this, message, title);

    public bool Confirm(string message, string title, string confirmText, bool danger = false) =>
        ModernDialog.Confirm(this, message, title, confirmText, "Hủy", danger: danger);

    public void ToastSuccess(string message, string? title = null) => Toaster.Success(this, message, title);

    public void ToastError(string message, string? title = null) => Toaster.Error(this, message, title);
}
