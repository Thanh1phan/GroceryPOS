using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Authentication;
using GroceryPOS.Application.Common;
using GroceryPOS.Domain.Auditing;
using GroceryPOS.Domain.Identity;

namespace GroceryPOS.Application.Catalog;

public interface IProductImportExportAppService
{
    /// <summary>Exports every product (as shown on the product screen) to an .xlsx workbook. Requires <c>products.manage</c>.</summary>
    Task<Result<byte[]>> ExportAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Upserts products from an .xlsx workbook, matched by code. Requires <c>products.manage</c>; if any matched
    /// row would change an existing product's cost/sell price, <c>prices.change</c> is also required for the
    /// whole file — rejected up front, before anything is written, when missing. The same goes for a
    /// "Đơn vị quy đổi" cell that adds a pack or changes a pack's size or price. Unknown categories and unreadable
    /// pack cells fail that row (before anything of it is written) rather than being guessed. Never silently drops
    /// a row: every failure is reported.
    /// </summary>
    Task<Result<ImportSummary>> ImportAsync(Stream xlsxFile, CancellationToken cancellationToken = default);
}

public sealed class ProductImportExportService : IProductImportExportAppService
{
    private readonly IProductService _products;
    private readonly IProductRepository _productRepository;
    private readonly IProductUnitService _units;
    private readonly ICategoryRepository _categories;
    private readonly IProductImportExportService _transcoder;
    private readonly ICurrentUser _currentUser;
    private readonly IAuditService _audit;
    private readonly IUnitOfWork _unitOfWork;

    public ProductImportExportService(
        IProductService products,
        IProductRepository productRepository,
        IProductUnitService units,
        ICategoryRepository categories,
        IProductImportExportService transcoder,
        ICurrentUser currentUser,
        IAuditService audit,
        IUnitOfWork unitOfWork)
    {
        _products = products;
        _productRepository = productRepository;
        _units = units;
        _categories = categories;
        _transcoder = transcoder;
        _currentUser = currentUser;
        _audit = audit;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<byte[]>> ExportAsync(CancellationToken cancellationToken = default)
    {
        if (Authorize() is { } denied)
        {
            return denied;
        }

        var products = await _products.ListAsync(cancellationToken);
        if (products.IsFailure)
        {
            return products.Error;
        }

        var unitCells = (await _productRepository.ListAsync(cancellationToken))
            .Where(p => p.Units.Count > 0)
            .ToDictionary(p => p.Id, p => ProductUnitsCell.Format(p.Units.Select(u => new ProductUnitInput(u.Name, u.Factor, u.SellPrice, u.Barcode))));
        var bytes = await _transcoder.ExportAsync(products.Value, unitCells, cancellationToken);
        _audit.Record(AuditActions.ProductExported, details: $"{products.Value.Count} sản phẩm");
        await _unitOfWork.SaveChangesAsync(cancellationToken); // the audit entry is only written on save
        return bytes;
    }

    public async Task<Result<ImportSummary>> ImportAsync(Stream xlsxFile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(xlsxFile);
        if (Authorize() is { } denied)
        {
            return denied;
        }

        var rows = await _transcoder.ParseAsync(xlsxFile, cancellationToken);
        var existingByCode = (await _productRepository.ListAsync(cancellationToken))
            .ToDictionary(p => p.Code, p => p, StringComparer.OrdinalIgnoreCase);

        // Pack cells are read before anything is written: a bad one fails its row, a good one may need prices.change.
        var packs = new Dictionary<ProductImportRow, Result<IReadOnlyList<ProductUnitInput>>>(ReferenceEqualityComparer.Instance);
        foreach (var row in rows.Where(r => r.UnitsCell is not null))
        {
            packs[row] = ProductUnitsCell.Parse(row.UnitsCell!, row.Unit, row.Barcode);
        }

        var changesPrice = rows.Any(r =>
            existingByCode.TryGetValue(r.Code.Trim(), out var existing) &&
            (r.CostPrice != existing.CostPrice || r.SellPrice != existing.SellPrice));
        changesPrice |= packs.Any(p => p.Value.IsSuccess && ProductUnitsCell.SetsPrice(
            p.Value.Value,
            existingByCode.TryGetValue(p.Key.Code.Trim(), out var existing) ? UnitsOf(existing) : []));
        if (changesPrice && !_currentUser.HasPermission(Permissions.PricesChange))
        {
            return ProductErrors.PriceChangeNotAllowed;
        }

        var categoriesByName = (await _categories.ListAsync(cancellationToken))
            .ToDictionary(c => c.Name, c => c, StringComparer.OrdinalIgnoreCase);

        var results = new List<ImportRowResult>();
        var created = 0;
        var updated = 0;
        foreach (var row in rows)
        {
            var result = await ImportRowAsync(row, packs.GetValueOrDefault(row), existingByCode, categoriesByName, cancellationToken);
            results.Add(result);
            if (result.Outcome == ImportRowOutcome.Created)
            {
                created++;
            }
            else if (result.Outcome == ImportRowOutcome.Updated)
            {
                updated++;
            }
        }

        var failed = results.Count(r => r.Outcome == ImportRowOutcome.Failed);
        var unitsChanged = results.Count(r => r.UnitsChanged);
        _audit.Record(
            AuditActions.ProductImported,
            details: $"Tạo mới {created}, cập nhật {updated}, lỗi {failed}" + (unitsChanged > 0 ? $", đổi đơn vị quy đổi {unitsChanged}" : string.Empty));
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return new ImportSummary(created, updated, failed, results);
    }

    private async Task<ImportRowResult> ImportRowAsync(
        ProductImportRow row,
        Result<IReadOnlyList<ProductUnitInput>>? packs,
        IReadOnlyDictionary<string, Domain.Catalog.Product> existingByCode,
        IReadOnlyDictionary<string, Domain.Catalog.Category> categoriesByName,
        CancellationToken cancellationToken)
    {
        if (!categoriesByName.TryGetValue(row.CategoryName.Trim(), out var category))
        {
            return new ImportRowResult(row.RowNumber, row.Code, ImportRowOutcome.Failed, $"Danh mục \"{row.CategoryName}\" không tồn tại, vui lòng tạo danh mục trước.");
        }

        if (packs is { IsFailure: true })
        {
            return new ImportRowResult(row.RowNumber, row.Code, ImportRowOutcome.Failed, packs.Error.Message);
        }

        var units = packs?.Value;
        if (units is not null && await PackBarcodeConflictAsync(row, units, cancellationToken) is { } conflict)
        {
            return new ImportRowResult(row.RowNumber, row.Code, ImportRowOutcome.Failed, conflict);
        }

        var request = new SaveProductRequest(row.Code, row.Barcode, row.Name, category.Id, row.Unit, row.CostPrice, row.SellPrice, row.VatRate, row.MinStockLevel);
        var existing = existingByCode.GetValueOrDefault(row.Code.Trim());
        var oldSellPrice = existing?.SellPrice ?? 0; // read before the update: the tracked entity is the one changed
        var oldUnits = existing is null ? [] : UnitsOf(existing);

        var result = existing is null
            ? await _products.CreateAsync(request, cancellationToken)
            : await _products.UpdateAsync(existing.Id, request, cancellationToken);

        if (result.IsFailure)
        {
            return new ImportRowResult(row.RowNumber, row.Code, ImportRowOutcome.Failed, result.Error.Message);
        }

        if (result.Value.IsActive != row.IsActive)
        {
            await _products.SetActiveAsync(result.Value.Id, row.IsActive, cancellationToken);
        }

        var unitsChanged = false;
        if (units is not null && ProductUnitsCell.Differs(units, oldUnits))
        {
            var savedUnits = await _units.SaveAsync(result.Value.Id, units, cancellationToken);
            if (savedUnits.IsFailure)
            {
                // Checked up front, so only a change made meanwhile gets here; the product itself is saved.
                return new ImportRowResult(
                    row.RowNumber,
                    row.Code,
                    ImportRowOutcome.Failed,
                    $"Đã lưu sản phẩm nhưng chưa lưu đơn vị quy đổi: {savedUnits.Error.Message}");
            }

            unitsChanged = true;
        }

        var saved = result.Value;
        var unitsWarning = unitsChanged ? ProductUnitsCell.Warning(units!, saved.Unit, saved.SellPrice, saved.CostPrice) : null;
        if (existing is null)
        {
            return new ImportRowResult(row.RowNumber, row.Code, ImportRowOutcome.Created, unitsWarning)
            {
                UnitsChanged = unitsChanged,
                UnitsWarning = unitsWarning,
            };
        }

        var review = PackPriceReview.For(
            saved.Code,
            saved.Name,
            saved.Unit,
            oldSellPrice,
            saved.SellPrice,
            saved.CostPrice,
            UnitsOf(existing));
        if (review is { NeedsAttention: true })
        {
            unitsWarning = null; // the pack review after the new base price already lists the packs to look at
        }

        return new ImportRowResult(row.RowNumber, row.Code, ImportRowOutcome.Updated, unitsWarning ?? review?.ShortText, review)
        {
            UnitsChanged = unitsChanged,
            UnitsWarning = unitsWarning,
        };
    }

    private static IReadOnlyList<ProductUnitInput> UnitsOf(Domain.Catalog.Product product) =>
        product.Units.OrderBy(u => u.Factor).Select(u => new ProductUnitInput(u.Name, u.Factor, u.SellPrice, u.Barcode)).ToList();

    /// <summary>A pack barcode already used by another product (its own barcode or one of its packs) fails the row.</summary>
    private async Task<string?> PackBarcodeConflictAsync(
        ProductImportRow row, IReadOnlyList<ProductUnitInput> units, CancellationToken cancellationToken)
    {
        foreach (var unit in units)
        {
            if (Domain.Catalog.Barcode.Normalize(unit.Barcode) is { } barcode
                && await _productRepository.GetByBarcodeAsync(barcode, cancellationToken) is { } owner
                && !string.Equals(owner.Code, row.Code.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return $"Đơn vị quy đổi: mã vạch \"{barcode}\" của \"{unit.Name}\" đang dùng cho sản phẩm {owner.Code} – {owner.Name}.";
            }
        }

        return null;
    }

    private Error? Authorize()
    {
        if (_currentUser.Session is null)
        {
            return AuthErrors.NotAuthenticated;
        }

        return _currentUser.HasPermission(Permissions.ProductsManage)
            ? null
            : Error.Forbidden("Bạn không có quyền nhập/xuất dữ liệu sản phẩm.");
    }
}
