using GroceryPOS.Application.Formatting;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Inputs;

namespace GroceryPOS.App.Forms.Pos;

/// <summary>Lưu tạm đơn (F10): optional name to recognise the customer when they come back.</summary>
internal sealed class ParkOrderDialog : BaseEditDialog
{
    private readonly ModernTextBox _label;

    public ParkOrderDialog(int lineCount, decimal total, string defaultLabel)
        : base("Lưu tạm đơn", contentWidth: 380)
    {
        ConfirmDiscard = false;
        SaveText = "Lưu tạm";

        AddNote(
            $"Đơn {lineCount} mặt hàng · {Vnd.Format(total)} sẽ được lưu tạm để bán cho khách tiếp theo. Gọi lại bằng F11.",
            NoteTone.Muted);
        _label = AddField("Ghi chú để nhận ra khách", new ModernTextBox
        {
            IconGlyph = Glyphs.Edit,
            PlaceholderText = $"Mặc định: {defaultLabel}",
            HelperText = "Ví dụ: Chị áo xanh, Anh Tư giao hàng…",
            MaxLength = Application.Sales.ParkedOrderRules.MaxLabelLength,
        });
    }

    public string? OrderLabel => string.IsNullOrWhiteSpace(_label.Text) ? null : _label.Text.Trim();

    protected override Task<string?> SaveAsync() => Task.FromResult<string?>(null);
}
