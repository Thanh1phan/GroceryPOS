using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Inputs;

namespace GroceryPOS.App.Forms.Pos;

/// <summary>Asks for the invoice number to reprint (pre-filled with the last invoice of this counter).</summary>
internal sealed class ReprintDialog : BaseEditDialog
{
    private readonly ModernTextBox _code;

    public ReprintDialog(string? lastCode)
        : base("In lại hóa đơn", contentWidth: 360)
    {
        ConfirmDiscard = false;
        SaveText = "Xem & in";
        SaveButton.IconGlyph = Glyphs.Print;

        AddNote("Nhập hoặc quét số hóa đơn. Bản in lại được đánh dấu và ghi nhật ký.", NoteTone.Muted);
        _code = AddField("Số hóa đơn", new ModernTextBox
        {
            IconGlyph = Glyphs.Document,
            PlaceholderText = "Ví dụ HD261025-0001",
            Text = lastCode ?? string.Empty,
        });
    }

    public string Code => _code.Text.Trim();

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _code.Focus();
        _code.SelectAll();
    }

    protected override Task<string?> SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(_code.Text))
        {
            _code.SetError("Vui lòng nhập số hóa đơn.");
            _code.Focus();
            return Task.FromResult<string?>(string.Empty);
        }

        return Task.FromResult<string?>(null);
    }
}
