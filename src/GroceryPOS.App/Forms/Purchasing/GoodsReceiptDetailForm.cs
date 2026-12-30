using GroceryPOS.Application.Purchasing;
using GroceryPOS.Presentation.Purchasing;
using GroceryPOS.UI.Controls.Grids;
using GroceryPOS.UI.Controls.Icons;

namespace GroceryPOS.App.Forms.Purchasing;

/// <summary>
/// Chi tiết phiếu nhập: read-only view of a completed or cancelled goods receipt – status and what it did to stock and
/// supplier debt, facts, amounts as KPI cards, and the lines with landed cost and the margin each new selling price
/// leaves (red at a loss). State lives in the tested <see cref="GoodsReceiptDetailBoard"/>; layout in
/// <see cref="SlipDetailForm"/>.
/// </summary>
internal sealed class GoodsReceiptDetailForm : SlipDetailForm
{
    public GoodsReceiptDetailForm(GoodsReceiptDto receipt, TimeSpan storeOffset)
        : this(new GoodsReceiptDetailBoard(receipt, storeOffset))
    {
    }

    private GoodsReceiptDetailForm(GoodsReceiptDetailBoard board)
        : base(
            board.Title,
            board.Status,
            board.Heading,
            board.Notice,
            board.Facts,
            board.Stats,
            [Glyphs.Calculator, Glyphs.Money, Glyphs.Document, Glyphs.Package],
            board.Summary,
            BuildGrid(board),
            board.ToText)
    {
    }

    private static ModernDataGrid BuildGrid(GoodsReceiptDetailBoard board)
    {
        var grid = new ModernDataGrid { ShowPager = false, PageSize = 1000, EmptyText = "Phiếu không có dòng hàng nào." };
        grid.AddTextColumn(nameof(GoodsReceiptDetailRow.ProductCode), "Mã SP", width: 100);
        grid.AddTextColumn(nameof(GoodsReceiptDetailRow.ProductName), "Tên sản phẩm");
        grid.AddTextColumn(nameof(GoodsReceiptDetailRow.Unit), "ĐVT", width: 105, searchable: false);
        grid.AddNumberColumn(nameof(GoodsReceiptDetailRow.Quantity), "SL", width: 80, decimals: 3);
        grid.AddMoneyColumn(nameof(GoodsReceiptDetailRow.UnitCost), "Giá nhập", width: 110);
        grid.AddMoneyColumn(nameof(GoodsReceiptDetailRow.DiscountAmount), "CK dòng", width: 100);
        grid.AddMoneyColumn(nameof(GoodsReceiptDetailRow.AllocatedDiscount), "CK phân bổ", width: 100);
        grid.AddMoneyColumn(nameof(GoodsReceiptDetailRow.FinalAmount), "Thành tiền", width: 120);
        grid.AddMoneyColumn(nameof(GoodsReceiptDetailRow.EffectiveUnitCost), "Giá thực", width: 110);
        grid.AddMoneyColumn(nameof(GoodsReceiptDetailRow.NewSellPrice), "Giá bán mới", width: 110);
        grid.AddTextColumn(nameof(GoodsReceiptDetailRow.Margin), "Lãi gộp", width: 150, searchable: false);
        grid.AddTextColumn(nameof(GoodsReceiptDetailRow.Lot), "Lô / HSD", width: 150);
        ColorColumn<GoodsReceiptDetailRow>(grid, nameof(GoodsReceiptDetailRow.Margin), r => r.MarginTone);
        grid.SetItems(board.Rows.ToList());
        return grid;
    }
}
