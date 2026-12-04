using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Sales;
using GroceryPOS.UI.Controls.Buttons;
using GroceryPOS.UI.Controls.Feedback;
using GroceryPOS.UI.Controls.Grids;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Inputs;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms.Pos;

/// <summary>
/// Quick product search for the counter (F3): type part of a name, code or barcode (accent-insensitive, "2*mì" keeps
/// the quantity), ↓ moves into the results, Enter / double-click picks. Passive MVP view of
/// <see cref="ProductSearchPresenter"/>.
/// </summary>
internal sealed class PosProductSearchDialog : Form, IProductSearchView
{
    private readonly ProductSearchPresenter _presenter;
    private readonly ModernTextBox _term;
    private readonly ModernDataGrid _results;
    private readonly ToneLabel _status;
    private readonly ModernButton _pick;
    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = 250 };

    public PosProductSearchDialog(ProductSearchPresenter presenter)
    {
        _presenter = presenter;
        Text = "Tìm sản phẩm";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ClientSize = new Size(820, 540);
        MinimumSize = new Size(560, 380);
        Padding = new Padding(16);

        _term = new ModernTextBox
        {
            Dock = DockStyle.Top,
            IconGlyph = Glyphs.Search,
            PlaceholderText = "Tên, mã hoặc mã vạch sản phẩm (2*tên để chọn số lượng)…",
            Text = presenter.InitialTerm,
            ReserveMessageSpace = false,
        };
        _term.InnerTextBox.TextChanged += (_, _) =>
        {
            _debounce.Stop();
            _debounce.Start();
        };
        _results = new ModernDataGrid
        {
            Dock = DockStyle.Fill,
            ShowSearch = false,
            ShowPager = false,
            PageSize = ProductSearchPresenter.Take,
            EmptyText = "Không có sản phẩm để hiển thị.",
        };
        _results.AddTextColumn(nameof(ProductSearchRow.Code), "Mã", width: 100);
        _results.AddTextColumn(nameof(ProductSearchRow.Name), "Tên sản phẩm");
        _results.AddTextColumn(nameof(ProductSearchRow.Unit), "ĐVT", width: 70);
        _results.AddMoneyColumn(nameof(ProductSearchRow.SellPrice), "Giá bán", width: 120);
        _results.AddTextColumn(nameof(ProductSearchRow.StockText), "Tồn", width: 120);
        _results.RowActivated += async (_, _) => await PickAsync();
        _results.InnerGrid.CellFormatting += OnCellFormatting;
        _term.InnerTextBox.KeyDown += async (_, e) =>
        {
            if (e.KeyCode == Keys.Down)
            {
                FocusResults();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                await PickAsync();
            }
        };

        _status = new ToneLabel { Dock = DockStyle.Bottom, Height = 30, TextAlign = ContentAlignment.MiddleLeft, Tone = LabelTone.Muted };

        _pick = new ModernButton { Text = "Chọn (Enter)", Variant = ButtonVariant.Primary, Dock = DockStyle.Right, Width = 140 };
        _pick.Click += async (_, _) => await PickAsync();
        var close = new ModernButton { Text = "Đóng (Esc)", Variant = ButtonVariant.Secondary, Dock = DockStyle.Right, Width = 120, DialogResult = DialogResult.Cancel };
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(0, 12, 0, 0) };
        footer.Controls.AddRange([_pick, new Panel { Dock = DockStyle.Right, Width = 8 }, close]);

        CancelButton = close;
        Controls.Add(_results);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 8 });
        Controls.Add(_term);
        Controls.Add(_status);
        Controls.Add(footer);

        _debounce.Tick += async (_, _) =>
        {
            _debounce.Stop();
            await _presenter.SearchAsync(_term.Text);
        };

        Load += async (_, _) =>
        {
            ThemeManager.Track(this);
            _debounce.Stop();
            _term.Focus();
            _term.InnerTextBox.SelectionStart = _term.Text.Length;
            await _presenter.SearchAsync(_term.Text);
        };

        _presenter.Attach(this);
    }

    /// <summary>Product and quantity to put in the cart when the dialog closes with OK.</summary>
    public ProductSearchPick? Selected => _presenter.Selected;

    public bool IsAlive => !IsDisposed && !Disposing && IsHandleCreated;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _debounce.Dispose();
        }

        base.Dispose(disposing);
    }

    private async Task PickAsync()
    {
        _debounce.Stop();
        if (await _presenter.PickAsync(_term.Text, _results.GetSelected<ProductSearchRow>()) && IsAlive)
        {
            DialogResult = DialogResult.OK;
        }
    }

    private void OnCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.CellStyle is not { } style
            || _results.InnerGrid.Rows[e.RowIndex].Tag is not ProductSearchRow row
            || _results.Columns[e.ColumnIndex].DataPropertyName != nameof(ProductSearchRow.StockText))
        {
            return;
        }

        style.ForeColor = row.StockTone.ToColor(ThemeManager.Current.Colors, style.ForeColor);
    }

    public void ShowResults(IReadOnlyList<ProductSearchRow> rows, ProductSearchRow? select)
    {
        _results.SetItems(rows);
        if (select is not null)
        {
            _results.SelectItem(select);
        }
        else if (rows.Count > 0)
        {
            _results.SelectItem(rows[0]);
        }
    }

    public void ShowStatus(string text, Tone tone)
    {
        _status.Text = text;
        _status.Tone = tone.ToLabelTone();
    }

    public void SetBusy(bool busy)
    {
        UseWaitCursor = busy;
        _pick.Enabled = !busy;
    }

    public void FocusResults()
    {
        if (_results.InnerGrid.Rows.Count > 0)
        {
            _results.InnerGrid.Focus();
        }
    }

    public void ShowWarning(string message, string title) => ModernDialog.Warning(this, message, title);

    public void ShowInfo(string message, string title) => ModernDialog.Info(this, message, title);

    public bool Confirm(string message, string title, string confirmText, bool danger = false) =>
        ModernDialog.Confirm(this, message, title, confirmText, "Hủy", danger: danger);

    public void ToastSuccess(string message, string? title = null) => Toaster.Success(this, message, title);

    public void ToastError(string message, string? title = null) => Toaster.Error(this, message, title);
}
