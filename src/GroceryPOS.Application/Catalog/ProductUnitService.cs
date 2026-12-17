using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Authentication;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Sales;
using GroceryPOS.Domain.Auditing;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Identity;

namespace GroceryPOS.Application.Catalog;

/// <summary>One conversion unit as typed in the dialog: "thùng", 24, 340.000 ₫, barcode of the case.</summary>
public sealed record ProductUnitInput(string Name, int Factor, decimal SellPrice, string? Barcode = null);

/// <summary>A product with its base unit (prices and cost per base unit) and conversion units, smallest first.</summary>
public sealed record ProductUnitsDto(
    int ProductId,
    string Code,
    string Name,
    string BaseUnit,
    decimal CostPrice,
    decimal SellPrice,
    IReadOnlyList<ProductUnitInput> Units);

public interface IProductUnitService
{
    /// <summary>Requires <c>products.view</c>.</summary>
    Task<Result<ProductUnitsDto>> GetAsync(int productId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the conversion units (đơn vị quy đổi) of a product. Requires <c>products.manage</c>; adding a unit or
    /// changing its price or factor sets a selling price, so it also requires <c>prices.change</c>. Invoices already
    /// made keep the unit, factor and price they were sold with.
    /// </summary>
    Task<Result<ProductUnitsDto>> SaveAsync(int productId, IReadOnlyList<ProductUnitInput> units, CancellationToken cancellationToken = default);
}

public sealed class ProductUnitService : IProductUnitService
{
    private readonly IProductRepository _products;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUser _currentUser;
    private readonly IAuditService _audit;

    public ProductUnitService(IProductRepository products, IUnitOfWork unitOfWork, ICurrentUser currentUser, IAuditService audit)
    {
        _products = products;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _audit = audit;
    }

    public async Task<Result<ProductUnitsDto>> GetAsync(int productId, CancellationToken cancellationToken = default)
    {
        if (Authorize(Permissions.ProductsView) is { } denied)
        {
            return denied;
        }

        var product = await _products.GetByIdAsync(productId, cancellationToken);
        return product is null ? ProductErrors.NotFound(productId) : ToDto(product);
    }

    public async Task<Result<ProductUnitsDto>> SaveAsync(
        int productId, IReadOnlyList<ProductUnitInput> units, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(units);
        if (Authorize(Permissions.ProductsManage) is { } denied)
        {
            return denied;
        }

        var product = await _products.GetByIdAsync(productId, cancellationToken);
        if (product is null)
        {
            return ProductErrors.NotFound(productId);
        }

        var before = product.Units.Select(u => u.ToSpec()).ToList();
        if (!_currentUser.HasPermission(Permissions.PricesChange) && units.Any(u => SetsPrice(u, before)))
        {
            return ProductErrors.PriceChangeNotAllowed;
        }

        foreach (var unit in units)
        {
            if (Barcode.Normalize(unit.Barcode) is { } barcode
                && await _products.GetByBarcodeAsync(barcode, cancellationToken) is { } owner
                && owner.Id != productId)
            {
                return Error.Conflict($"Mã vạch \"{barcode}\" của \"{unit.Name}\" đang dùng cho sản phẩm {owner.Code} – {owner.Name}.");
            }
        }

        try
        {
            if (!product.SetUnits(units.Select(u => new ProductUnitSpec(u.Name, u.Factor, u.SellPrice, u.Barcode))))
            {
                return ToDto(product); // nothing changed: nothing to save or audit
            }
        }
        catch (DomainException ex)
        {
            return SaleErrors.From(ex);
        }

        _audit.Record(AuditActions.ProductUnitsChanged, nameof(Product), product.Code, $"{Describe(before, product)} → {Describe(product.Units.Select(u => u.ToSpec()), product)}");
        foreach (var unit in product.Units)
        {
            if (before.FirstOrDefault(b => ProductUnit.SameName(b.Name, unit.Name)) is { } old && old.SellPrice != unit.SellPrice)
            {
                _audit.Record(
                    AuditActions.PriceChanged, nameof(Product), product.Code, $"Giá bán {unit.Name} {old.SellPrice:0} → {unit.SellPrice:0}");
            }
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return ToDto(product);
    }

    private static bool SetsPrice(ProductUnitInput unit, IEnumerable<ProductUnitSpec> before) =>
        before.FirstOrDefault(b => ProductUnit.SameName(b.Name, unit.Name)) is not { } old
        || old.Factor != unit.Factor
        || old.SellPrice != unit.SellPrice;

    private static string Describe(IEnumerable<ProductUnitSpec> units, Product product)
    {
        var text = string.Join(", ", units.Select(u => $"{u.Name} = {u.Factor} {product.Unit} ({Vnd.Format(u.SellPrice)})"));
        return text.Length == 0 ? $"chỉ bán theo {product.Unit}" : text;
    }

    private static ProductUnitsDto ToDto(Product product) => new(
        product.Id, product.Code, product.Name, product.Unit, product.CostPrice, product.SellPrice,
        product.Units.OrderBy(u => u.Factor).Select(u => new ProductUnitInput(u.Name, u.Factor, u.SellPrice, u.Barcode)).ToList());

    private Error? Authorize(string permission)
    {
        if (_currentUser.Session is null)
        {
            return AuthErrors.NotAuthenticated;
        }

        return _currentUser.HasPermission(permission) ? null : Error.Forbidden("Bạn không có quyền sửa đơn vị quy đổi.");
    }
}
