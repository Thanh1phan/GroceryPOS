using GroceryPOS.Application.Catalog;
using GroceryPOS.Application.Common;
using GroceryPOS.UI.Controls.Buttons;
using GroceryPOS.UI.Controls.Grids;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Inputs;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms.Promotions;

/// <summary>
/// Product search of the promotion dialog: accent-insensitive on code, barcode, name and category (a barcode can be
/// scanned into the box), ↓ moves into the results, Enter / double-click picks. Only products on sale are listed.
/// </summary>
internal sealed class PromotionProductPicker : Form
{
    private readonly IReadOnlyList<ProductListItem> _catalog;
    private readonly ModernTextBox _term;
    private readonly ModernDataGrid _results;

    public PromotionProductPicker(IReadOnlyList<ProductListItem> catalog, string title)
    {
        _catalog = catalog;
        Text = title;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ClientSize = new Size(860, 520);
        Padding = new Padding(16);

        _term = new ModernTextBox { Dock = DockStyle.Top, IconGlyph = Glyphs.Search, PlaceholderText = "Tên, mã, mã vạch hoặc nhóm sản phẩm…" };
        _term.InnerTextBox.TextChanged += (_, _) => Filter();

        _results = new ModernDataGrid { Dock = DockStyle.Fill, ShowSearch = false, ShowPager = false, PageSize = 300, EmptyText = "Không tìm thấy sản phẩm đang kinh doanh phù hợp." };
        _results.AddTextColumn(nameof(ProductListItem.Code), "Mã", width: 100);
        _results.AddTextColumn(nameof(ProductListItem.Name), "Tên sản phẩm");
        _results.AddTextColumn(nameof(ProductListItem.CategoryName), "Nhóm", width: 130);
        _results.AddTextColumn(nameof(ProductListItem.Unit), "ĐVT", width: 60);
        _results.AddMoneyColumn(nameof(ProductListItem.CostPrice), "Giá vốn", width: 110);
        _results.AddMoneyColumn(nameof(ProductListItem.SellPrice), "Giá bán", width: 110);
        _results.RowActivated += (_, _) => Pick();
        _term.InnerTextBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Down)
            {
                _results.InnerGrid.Focus();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Enter)
            {
                PickExactOrSelected();
                e.SuppressKeyPress = true;
            }
        };

        var pick = new ModernButton { Text = "Chọn (Enter)", Variant = ButtonVariant.Primary, Dock = DockStyle.Right, Width = 140 };
        pick.Click += (_, _) => Pick();
        var close = new ModernButton { Text = "Đóng (Esc)", Variant = ButtonVariant.Secondary, Dock = DockStyle.Right, Width = 120, DialogResult = DialogResult.Cancel };
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(0, 12, 0, 0) };
        footer.Controls.AddRange([pick, new Panel { Dock = DockStyle.Right, Width = 8 }, close]);

        CancelButton = close;
        Controls.Add(_results);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 8 });
        Controls.Add(_term);
        Controls.Add(footer);

        Load += (_, _) =>
        {
            ThemeManager.Track(this);
            Filter();
            _term.Focus();
        };
    }

    public ProductListItem? SelectedProduct { get; private set; }

    private void Filter()
    {
        var term = _term.Text;
        _results.SetItems(string.IsNullOrWhiteSpace(term)
            ? _catalog
            : _catalog.Where(p => SearchText.Matches(term, p.Code, p.Barcode, p.Name, p.CategoryName)).ToList());
    }

    /// <summary>A scanned barcode or typed code picks its product straight away; otherwise the selected row.</summary>
    private void PickExactOrSelected()
    {
        var term = _term.Text.Trim();
        var exact = _catalog.FirstOrDefault(p =>
            string.Equals(p.Barcode, term, StringComparison.OrdinalIgnoreCase) || string.Equals(p.Code, term, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            SelectedProduct = exact;
            DialogResult = DialogResult.OK;
            return;
        }

        Pick();
    }

    private void Pick()
    {
        if (_results.GetSelected<ProductListItem>() is { } product)
        {
            SelectedProduct = product;
            DialogResult = DialogResult.OK;
        }
    }
}
