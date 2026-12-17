using System.Globalization;
using GroceryPOS.App.Forms;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Presentation.Catalog;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Inputs;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms.Dialogs;

/// <summary>
/// Đơn vị quy đổi: a small table (tên, số lượng, giá, mã vạch) with a live summary below – passive MVP view of
/// <see cref="ProductUnitsPresenter"/>. Barcodes can be scanned straight into their cell.
/// </summary>
internal sealed class ProductUnitsForm : BaseEditDialog, IProductUnitsView
{
    private const int NameWeight = 3;
    private const int FactorWeight = 4;
    private const int PriceWeight = 4;
    private const int BarcodeWeight = 5;

    private readonly ProductUnitsPresenter _presenter;
    private readonly List<Cells> _cells = new();
    private readonly FormNote _summary;

    public ProductUnitsForm(ProductUnitsPresenter presenter)
        : base(presenter.Title, contentWidth: 720)
    {
        _presenter = presenter;
        AcceptButton = null; // a barcode scanner sends Enter after the code: that must not save the dialog

        AddNote(presenter.Header);
        var table = AddField(null, new FormStack { Gap = 6 }, fullWidth: true, track: false);
        var header = table.Add(new FormCellRow());
        header.Add(new FormNote { Text = "Đơn vị", Tone = NoteTone.Muted }, NameWeight);
        header.Add(new FormNote { Text = $"Bằng bao nhiêu {presenter.Product.BaseUnit}", Tone = NoteTone.Muted }, FactorWeight);
        header.Add(new FormNote { Text = "Giá bán", Tone = NoteTone.Muted }, PriceWeight);
        header.Add(new FormNote { Text = "Mã vạch", Tone = NoteTone.Muted }, BarcodeWeight);

        foreach (var initial in presenter.InitialRows)
        {
            // Without prices.change only the name and barcode of an existing unit can be corrected.
            var locked = !presenter.CanChangePrice;
            var unused = locked && initial.IsEmpty;
            var row = table.Add(new FormCellRow());
            var name = row.Add(
                new ModernTextBox { Text = initial.Name, MaxLength = ProductUnit.NameMaxLength, ReadOnly = unused, ReserveMessageSpace = false },
                NameWeight);
            var factor = row.Add(
                new ModernNumericBox
                {
                    DecimalPlaces = 0,
                    Minimum = 0,
                    Maximum = ProductUnit.MaxFactor,
                    Value = initial.Factor == 0 ? null : initial.Factor,
                    ReadOnly = locked,
                    SuffixText = presenter.Product.BaseUnit,
                    ReserveMessageSpace = false,
                },
                FactorWeight);
            var price = row.Add(
                new ModernCurrencyBox { Value = initial.SellPrice == 0 ? null : initial.SellPrice, ReadOnly = locked, ReserveMessageSpace = false },
                PriceWeight);
            var barcode = row.Add(
                new ModernTextBox { Text = initial.Barcode, MaxLength = Barcode.MaxLength, ReadOnly = unused, PlaceholderText = "Quét hoặc nhập", ReserveMessageSpace = false },
                BarcodeWeight);
            _cells.Add(new Cells(name, factor, price, barcode));

            name.InnerTextBox.TextChanged += (_, _) => ShowSummary();
            factor.ValueChanged += (_, _) => ShowSummary();
            price.ValueChanged += (_, _) => ShowSummary();
        }

        _summary = AddNote(null, NoteTone.Muted, minLines: 2);
        if (!presenter.CanChangePrice)
        {
            AddNote("Bạn không có quyền thay đổi giá nên chỉ sửa được tên và mã vạch.", NoteTone.Warning);
        }

        Changes.Track("units", () => string.Join("|", CurrentRows().Select(r =>
            string.Create(CultureInfo.InvariantCulture, $"{r.Name};{r.Factor};{r.SellPrice};{r.Barcode}"))));
        _presenter.Attach(this);
        ShowSummary();
    }

    IReadOnlyList<ProductUnitRow> IProductUnitsView.Rows => CurrentRows();

    bool IView.IsAlive => IsAlive;

    void IProductUnitsView.FocusCell(int row, ProductUnitField field)
    {
        var cells = _cells[row];
        Control target = field switch
        {
            ProductUnitField.Factor => cells.Factor,
            ProductUnitField.SellPrice => cells.Price,
            ProductUnitField.Barcode => cells.Barcode,
            _ => cells.Name,
        };
        target.Focus();
    }

    protected override Task<string?> SaveAsync()
    {
        foreach (var cells in _cells)
        {
            cells.Factor.Commit(); // Ctrl+S while still typing a number
            cells.Price.Commit();
        }

        return _presenter.SaveAsync();
    }

    private List<ProductUnitRow> CurrentRows() => _cells
        .Select(c => new ProductUnitRow(c.Name.Text, (int)c.Factor.ValueOrZero, c.Price.ValueOrZero, c.Barcode.Text))
        .ToList();

    private void ShowSummary()
    {
        if (_summary is null || _cells.Count < ProductUnitsPresenter.RowCount)
        {
            return; // still building the rows
        }

        var (text, tone) = _presenter.Summary(CurrentRows());
        _summary.Set(text, tone.ToNoteTone());
    }

    void IView.ShowWarning(string message, string title) => ShowWarning(message, title);

    void IView.ShowInfo(string message, string title) => ShowInfo(message, title);

    bool IView.Confirm(string message, string title, string confirmText, bool danger) =>
        Confirm(message, title, confirmText, danger: danger);

    void IView.ToastSuccess(string message, string? title) => ToastSuccess(message, title);

    void IView.ToastError(string message, string? title) => ToastError(message, title);

    private sealed record Cells(ModernTextBox Name, ModernNumericBox Factor, ModernCurrencyBox Price, ModernTextBox Barcode);
}
