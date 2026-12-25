using GroceryPOS.Application.Catalog;

namespace GroceryPOS.Application.Abstractions;

/// <summary>
/// Dumb Excel row transcoding for the product catalog — no business rules (those live in
/// <see cref="Catalog.IProductImportExportAppService"/>). Implemented in Infrastructure with ClosedXML so
/// Application stays free of document-format dependencies.
/// </summary>
public interface IProductImportExportService
{
    /// <param name="unitCells">The "Đơn vị quy đổi" cell per product id (<see cref="ProductUnitsCell.Format"/>); missing = no packs.</param>
    Task<byte[]> ExportAsync(
        IReadOnlyList<ProductListItem> products,
        IReadOnlyDictionary<int, string> unitCells,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ProductImportRow>> ParseAsync(Stream xlsxFile, CancellationToken cancellationToken = default);
}

/// <summary>
/// One parsed row of a product import sheet. Deliberately has no stock-quantity field: stock can never be
/// set via import, matching <see cref="SaveProductRequest"/>.
/// </summary>
/// <param name="UnitsCell">The raw "Đơn vị quy đổi" cell (<see cref="ProductUnitsCell"/>); null when the column is
/// missing or the cell is blank, meaning the product's packs are left as they are.</param>
public sealed record ProductImportRow(
    int RowNumber,
    string Code,
    string? Barcode,
    string Name,
    string CategoryName,
    string Unit,
    decimal CostPrice,
    decimal SellPrice,
    decimal VatRate,
    decimal MinStockLevel,
    bool IsActive,
    string? UnitsCell = null);
