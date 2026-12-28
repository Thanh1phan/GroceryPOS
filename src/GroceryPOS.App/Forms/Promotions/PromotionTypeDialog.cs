using GroceryPOS.Domain.Promotions;
using GroceryPOS.UI.Controls.Buttons;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms.Promotions;

/// <summary>"Tạo khuyến mãi": choose the kind first (1, 2, 3 or click), since the type cannot change later.</summary>
internal sealed class PromotionTypeDialog : Form
{
    private static readonly (PromotionType Type, string Example)[] Choices =
    [
        (PromotionType.SpecialPrice, "Ví dụ: Sữa TH 1L 28.000 ₫ thay vì 32.000 ₫, giảm 10% cả nhóm bánh kẹo."),
        (PromotionType.BuyXGetY, "Ví dụ: mua 2 tặng 1, mua 2 gói mì tặng 1 quả trứng."),
        (PromotionType.ComboPrice, "Ví dụ: 1 mì + 1 trứng = 6.000 ₫, 3 gói bánh 10.000 ₫."),
    ];

    public PromotionTypeDialog()
    {
        Text = "Tạo khuyến mãi – chọn loại";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        KeyPreview = true;
        ClientSize = new Size(520, 300);
        Padding = new Padding(20);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = Choices.Length * 2 + 1 };
        for (var i = 0; i < Choices.Length; i++)
        {
            var (type, example) = Choices[i];
            var button = new ModernButton
            {
                Text = $"{i + 1}. {PromotionText.TypeName(type)}",
                Variant = i == 0 ? ButtonVariant.Primary : ButtonVariant.Secondary,
                Dock = DockStyle.Fill,
                Height = 40,
            };
            button.Click += (_, _) => Choose(type);
            layout.Controls.Add(button);
            layout.Controls.Add(new Label { Text = example, AutoSize = true, Margin = new Padding(4, 4, 0, 12) });
        }

        var cancel = new ModernButton { Text = "Đóng (Esc)", Variant = ButtonVariant.Ghost, Anchor = AnchorStyles.Right, Width = 120, DialogResult = DialogResult.Cancel };
        layout.Controls.Add(cancel);
        CancelButton = cancel;
        Controls.Add(layout);

        KeyDown += (_, e) =>
        {
            var index = e.KeyCode switch
            {
                Keys.D1 or Keys.NumPad1 => 0,
                Keys.D2 or Keys.NumPad2 => 1,
                Keys.D3 or Keys.NumPad3 => 2,
                _ => -1,
            };
            if (index >= 0)
            {
                Choose(Choices[index].Type);
                e.Handled = true;
            }
        };
        Load += (_, _) => ThemeManager.Track(this);
    }

    public PromotionType? SelectedType { get; private set; }

    private void Choose(PromotionType type)
    {
        SelectedType = type;
        DialogResult = DialogResult.OK;
    }
}
