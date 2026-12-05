using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Inputs;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms.Pos;

/// <summary>
/// Small prompt for the quantity of a cart / return line (3 decimals for weighed goods). Laid out by
/// <see cref="BaseEditDialog"/>, so a long product name wraps instead of being cut off.
/// </summary>
internal sealed class PosQuantityDialog : BaseEditDialog
{
    private readonly ModernNumericBox _quantity;

    public PosQuantityDialog(string productName, string unit, decimal current)
        : base("Số lượng", contentWidth: 340)
    {
        ConfirmDiscard = false;
        SaveText = "Đồng ý";
        SaveButton.IconGlyph = Glyphs.Accept;

        AddNote(productName, NoteTone.Normal, FontRole.Body, FontStyle.Bold);
        _quantity = AddField("Số lượng", new ModernNumericBox
        {
            DecimalPlaces = 3,
            Minimum = 0,
            Maximum = 100_000,
            SuffixText = unit,
            Value = current,
        });
    }

    public decimal Quantity => _quantity.ValueOrZero;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _quantity.Focus();
        _quantity.SelectAll();
    }

    protected override Task<string?> SaveAsync()
    {
        _quantity.Commit();
        if (!_quantity.ValidateValue())
        {
            return Task.FromResult<string?>(string.Empty);
        }

        if (_quantity.ValueOrZero <= 0)
        {
            _quantity.SetError("Số lượng phải lớn hơn 0.");
            _quantity.Focus();
            return Task.FromResult<string?>(string.Empty);
        }

        return Task.FromResult<string?>(null);
    }
}
