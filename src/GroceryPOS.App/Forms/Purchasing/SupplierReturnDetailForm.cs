using GroceryPOS.Application.Purchasing;
using GroceryPOS.Presentation.Purchasing;
using GroceryPOS.UI.Controls.Grids;
using GroceryPOS.UI.Controls.Icons;

namespace GroceryPOS.App.Forms.Purchasing;

/// <summary>
/// Chi tiết phiếu trả hàng NCC (phiếu TN…): read-only view of a posted supplier return – how it was settled (cash back
/// and / or debt offset), facts, KPI cards, and every line with its cost and the gap to the return price (red when
/// returned below cost). State lives in the tested <see cref="SupplierReturnDetailBoard"/>; layout in
/// <see cref="SlipDetailForm"/>.
/// </summary>
internal sealed class SupplierReturnDetailForm : SlipDetailForm
{
    public SupplierReturnDetailForm(SupplierReturnDto ret, TimeSpan storeOffset)
        : this(new SupplierReturnDetailBoard(ret, storeOffset))
    {
    }

    private SupplierReturnDetailForm(SupplierReturnDetailBoard board)
        : base(
            board.Title,
            null,
            board.Heading,
            board.Notice,
            board.Facts,
            board.Stats,
            [Glyphs.Package, Glyphs.Money, Glyphs.Document, Glyphs.Calculator],
            board.Summary,
            BuildGrid(board),
            board.ToText)
    {
    }

    private static ModernDataGrid BuildGrid(SupplierReturnDetailBoard board)
    {
        var grid = new ModernDataGrid { ShowPager = false, PageSize = 1000, EmptyText = "Phiếu không có dòng hàng nào." };
        grid.AddTextColumn(nameof(SupplierReturnDetailRow.ProductCode), "Mã SP", width: 100);
        grid.AddTextColumn(nameof(SupplierReturnDetailRow.ProductName), "Tên sản phẩm");
        grid.AddTextColumn(nameof(SupplierReturnDetailRow.Unit), "ĐVT", width: 60, searchable: false);
        grid.AddNumberColumn(nameof(SupplierReturnDetailRow.Quantity), "SL trả", width: 80, decimals: 3);
        grid.AddMoneyColumn(nameof(SupplierReturnDetailRow.UnitPrice), "Giá trả", width: 110);
        grid.AddMoneyColumn(nameof(SupplierReturnDetailRow.Amount), "Thành tiền", width: 120);
        grid.AddMoneyColumn(nameof(SupplierReturnDetailRow.CostPrice), "Giá vốn", width: 110);
        grid.AddMoneyColumn(nameof(SupplierReturnDetailRow.CostValue), "Giá trị vốn", width: 120);
        grid.AddTextColumn(nameof(SupplierReturnDetailRow.Difference), "Chênh lệch", width: 120, searchable: false);
        ColorColumn<SupplierReturnDetailRow>(grid, nameof(SupplierReturnDetailRow.Difference), r => r.DifferenceTone);
        grid.SetItems(board.Rows.ToList());
        return grid;
    }
}
