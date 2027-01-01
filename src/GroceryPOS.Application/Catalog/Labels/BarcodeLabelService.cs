using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Authentication;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Sales;
using GroceryPOS.Domain.Auditing;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Identity;

namespace GroceryPOS.Application.Catalog.Labels;

/// <summary>A product as the label dialog needs it (always read fresh, so a label never shows an old price).</summary>
public sealed record LabelProduct(int Id, string Code, string Name, string Unit, decimal SellPrice, string? Barcode, decimal StockQuantity, bool IsActive)
{
    public LabelItem ToLabel() => new(Id, Code, Name, Unit, SellPrice, Barcode);
}

/// <summary>An in-store code written to a product.</summary>
public sealed record AssignedBarcode(int ProductId, string ProductName, string Barcode);

/// <summary>Barcode labels: products to print, and in-store EAN-13 codes (20…) for products without a barcode.</summary>
public interface IBarcodeLabelService
{
    /// <summary>The products, freshly read, in the order asked; unknown ids are left out. Requires <c>products.view</c>.</summary>
    Task<Result<IReadOnlyList<LabelProduct>>> GetProductsAsync(IReadOnlyCollection<int> productIds, CancellationToken cancellationToken = default);

    /// <summary>The product whose barcode (or pack barcode) or code is exactly <paramref name="input"/>. Requires <c>products.view</c>.</summary>
    Task<Result<LabelProduct>> FindAsync(string input, CancellationToken cancellationToken = default);

    /// <summary>Active products that have no barcode, by name. Requires <c>products.view</c>.</summary>
    Task<Result<IReadOnlyList<LabelProduct>>> ListWithoutBarcodeAsync(CancellationToken cancellationToken = default);

    /// <summary>The next free in-store code, for the product dialog (not reserved: saving checks it again). Requires <c>products.manage</c>.</summary>
    Task<Result<string>> SuggestInStoreBarcodeAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gives every listed product that still has no barcode the next in-store code, in the order given, in one save;
    /// products that already have one (e.g. scanned in meanwhile on another machine) keep it. Requires <c>products.manage</c>.
    /// </summary>
    Task<Result<IReadOnlyList<AssignedBarcode>>> AssignInStoreBarcodesAsync(IReadOnlyCollection<int> productIds, CancellationToken cancellationToken = default);
}

public sealed class BarcodeLabelService : IBarcodeLabelService
{
    public const string AssignNotAllowed = "Bạn không có quyền tạo mã vạch cho sản phẩm.";

    private readonly IProductRepository _products;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUser _currentUser;
    private readonly IAuditService _audit;

    public BarcodeLabelService(IProductRepository products, IUnitOfWork unitOfWork, ICurrentUser currentUser, IAuditService audit)
    {
        _products = products;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _audit = audit;
    }

    public async Task<Result<IReadOnlyList<LabelProduct>>> GetProductsAsync(IReadOnlyCollection<int> productIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        if (Authorize(Permissions.ProductsView) is { } denied)
        {
            return denied;
        }

        var found = (await _products.GetByIdsAsync(productIds, cancellationToken)).ToDictionary(p => p.Id);
        IReadOnlyList<LabelProduct> ordered = productIds.Distinct().Where(found.ContainsKey).Select(id => ToDto(found[id])).ToList();
        return Result.Success(ordered);
    }

    public async Task<Result<LabelProduct>> FindAsync(string input, CancellationToken cancellationToken = default)
    {
        if (Authorize(Permissions.ProductsView) is { } denied)
        {
            return denied;
        }

        var text = input?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return Error.Validation("Vui lòng quét mã vạch hoặc nhập mã sản phẩm.");
        }

        var product = await _products.GetByBarcodeAsync(text, cancellationToken)
            ?? await _products.GetByCodeAsync(text, cancellationToken);
        return product is null ? SaleErrors.ProductNotFound(text) : ToDto(product);
    }

    public async Task<Result<IReadOnlyList<LabelProduct>>> ListWithoutBarcodeAsync(CancellationToken cancellationToken = default)
    {
        if (Authorize(Permissions.ProductsView) is { } denied)
        {
            return denied;
        }

        var products = await _products.ListAsync(cancellationToken);
        var comparer = StringComparer.Create(Formatting.Vnd.Culture, ignoreCase: true);
        IReadOnlyList<LabelProduct> items = products
            .Where(p => p.IsActive && p.Barcode is null)
            .OrderBy(p => p.Name, comparer)
            .Select(ToDto)
            .ToList();
        return Result.Success(items);
    }

    public async Task<Result<string>> SuggestInStoreBarcodeAsync(CancellationToken cancellationToken = default)
    {
        if (Authorize(Permissions.ProductsManage, AssignNotAllowed) is { } denied)
        {
            return denied;
        }

        try
        {
            var existing = await _products.ListBarcodesStartingWithAsync(InStoreBarcode.Prefix, cancellationToken);
            return InStoreBarcode.Next(existing)[0];
        }
        catch (DomainException ex)
        {
            return SaleErrors.From(ex);
        }
    }

    public async Task<Result<IReadOnlyList<AssignedBarcode>>> AssignInStoreBarcodesAsync(
        IReadOnlyCollection<int> productIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        if (Authorize(Permissions.ProductsManage, AssignNotAllowed) is { } denied)
        {
            return denied;
        }

        var found = (await _products.GetByIdsAsync(productIds, cancellationToken)).ToDictionary(p => p.Id);
        var targets = productIds.Distinct().Where(found.ContainsKey).Select(id => found[id]).Where(p => p.Barcode is null).ToList();
        if (targets.Count == 0)
        {
            return Result.Success<IReadOnlyList<AssignedBarcode>>(Array.Empty<AssignedBarcode>());
        }

        var assigned = new List<AssignedBarcode>(targets.Count);
        try
        {
            var existing = await _products.ListBarcodesStartingWithAsync(InStoreBarcode.Prefix, cancellationToken);
            var codes = InStoreBarcode.Next(existing, targets.Count);
            for (var i = 0; i < targets.Count; i++)
            {
                targets[i].SetBarcode(codes[i]);
                assigned.Add(new AssignedBarcode(targets[i].Id, targets[i].Name, codes[i]));
            }
        }
        catch (DomainException ex)
        {
            return SaleErrors.From(ex);
        }

        foreach (var item in assigned)
        {
            _audit.Record(AuditActions.ProductUpdated, nameof(Product), found[item.ProductId].Code, $"Tạo mã vạch nội bộ {item.Barcode}");
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success<IReadOnlyList<AssignedBarcode>>(assigned);
    }

    private static LabelProduct ToDto(Product product) =>
        new(product.Id, product.Code, product.Name, product.Unit, product.SellPrice, product.Barcode, product.StockQuantity, product.IsActive);

    private Error? Authorize(string permission, string? deniedMessage = null)
    {
        if (_currentUser.Session is null)
        {
            return AuthErrors.NotAuthenticated;
        }

        return _currentUser.HasPermission(permission)
            ? null
            : deniedMessage is null ? Error.Forbidden() : Error.Forbidden(deniedMessage);
    }
}
