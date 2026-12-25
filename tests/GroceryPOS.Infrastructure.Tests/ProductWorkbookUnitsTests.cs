using ClosedXML.Excel;
using GroceryPOS.Application.Catalog;
using GroceryPOS.Infrastructure.Catalog;

namespace GroceryPOS.Infrastructure.Tests;

/// <summary>The "Đơn vị quy đổi" column survives an export → import round trip; an old file without it keeps packs.</summary>
public sealed class ProductWorkbookUnitsTests
{
    private static ProductListItem Item(int id, string code) =>
        new(id, code, null, "Bia Tiger", 1, "Đồ uống", "lon", 12_500, 15_000, 10, 48, 24, true);

    [Fact]
    public async Task Units_column_round_trips_and_blank_cells_read_as_keep()
    {
        var transcoder = new ClosedXmlProductImportExportService();
        var bytes = await transcoder.ExportAsync(
            [Item(1, "BIA01"), Item(2, "BIA02")],
            new Dictionary<int, string> { [1] = "lốc:6:88000; thùng:24:340000:8934588012341" });

        using (var workbook = new XLWorkbook(new MemoryStream(bytes)))
        {
            var sheet = workbook.Worksheets.First();
            Assert.Equal("Đơn vị quy đổi", sheet.Cell(1, 12).GetString());
            Assert.Contains("tên:số lượng:giá bán", sheet.Cell(1, 12).GetComment().Text);
        }

        var rows = await transcoder.ParseAsync(new MemoryStream(bytes));

        Assert.Equal("lốc:6:88000; thùng:24:340000:8934588012341", rows.Single(r => r.Code == "BIA01").UnitsCell);
        Assert.Null(rows.Single(r => r.Code == "BIA02").UnitsCell);
    }

    [Fact]
    public async Task A_sheet_without_the_column_reads_every_row_as_keep()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Sản phẩm");
        string[] headers = ["Mã", "Tên", "Danh mục", "Đơn vị", "Giá vốn", "Giá bán", "Thuế VAT (%)"];
        for (var i = 0; i < headers.Length; i++)
        {
            sheet.Cell(1, i + 1).Value = headers[i];
        }

        sheet.Cell(2, 1).Value = "BIA01";
        sheet.Cell(2, 2).Value = "Bia Tiger";
        sheet.Cell(2, 3).Value = "Đồ uống";
        sheet.Cell(2, 4).Value = "lon";
        sheet.Cell(2, 5).Value = 12_500;
        sheet.Cell(2, 6).Value = 15_000;
        sheet.Cell(2, 7).Value = 10;
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;

        var row = Assert.Single(await new ClosedXmlProductImportExportService().ParseAsync(stream));

        Assert.Null(row.UnitsCell);
    }
}
