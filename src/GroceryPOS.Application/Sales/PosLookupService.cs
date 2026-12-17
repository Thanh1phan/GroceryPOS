using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Common;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Partners;

namespace GroceryPOS.Application.Sales;

public interface IPosLookupService
{
    /// <summary>
    /// Resolves what the cashier scanned or typed in the POS input box: a barcode first, then a product code.
    /// Only active products are returned. The barcode of a conversion unit (thùng, lốc…) returns the product in that unit.
    /// </summary>
    Task<Result<PosProductDto>> FindForScanAsync(string input, CancellationToken cancellationToken = default);

    /// <summary>Quick search by name/code/barcode for the POS search popup.</summary>
    Task<IReadOnlyList<PosProductDto>> SearchAsync(string term, int take = 20, CancellationToken cancellationToken = default);

    /// <summary>Finds a member by phone number (any common VN format).</summary>
    Task<Result<Customer>> FindCustomerByPhoneAsync(string phone, CancellationToken cancellationToken = default);
}

public sealed class PosLookupService : IPosLookupService
{
    private readonly IProductRepository _products;
    private readonly ICustomerRepository _customers;

    public PosLookupService(IProductRepository products, ICustomerRepository customers)
    {
        _products = products;
        _customers = customers;
    }

    public async Task<Result<PosProductDto>> FindForScanAsync(string input, CancellationToken cancellationToken = default)
    {
        var text = input?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return Error.Validation("Vui lòng quét mã vạch hoặc nhập mã sản phẩm.");
        }

        Product? product = null;
        if (Barcode.Normalize(text) is { } barcode)
        {
            product = await _products.GetByBarcodeAsync(barcode, cancellationToken);
        }

        product ??= await _products.GetByCodeAsync(text.ToUpperInvariant(), cancellationToken);

        if (product is null)
        {
            return SaleErrors.ProductNotFound(text);
        }

        if (!product.IsActive)
        {
            return new Error("sale.product", $"Sản phẩm \"{product.Name}\" đã ngừng kinh doanh.");
        }

        return ToScannedUnit(product, text);
    }

    public async Task<IReadOnlyList<PosProductDto>> SearchAsync(string term, int take = 20, CancellationToken cancellationToken = default)
    {
        var text = term?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return Array.Empty<PosProductDto>();
        }

        var found = await _products.SearchAsync(text, Math.Clamp(take, 1, 100), cancellationToken);
        return found.Where(p => p.IsActive).Select(p => ToScannedUnit(p, text)).ToList();
    }

    public async Task<Result<Customer>> FindCustomerByPhoneAsync(string phone, CancellationToken cancellationToken = default)
    {
        string? normalized;
        try
        {
            normalized = PhoneNumber.NormalizeOptional(phone);
        }
        catch (Domain.Common.DomainException ex)
        {
            return SaleErrors.From(ex);
        }

        if (normalized is null)
        {
            return Error.Validation("Vui lòng nhập số điện thoại khách hàng.");
        }

        var customer = await _customers.GetByPhoneAsync(normalized, cancellationToken);
        if (customer is null || !customer.IsActive)
        {
            return SaleErrors.CustomerNotFound;
        }

        return customer;
    }

    /// <summary>The product in its base unit, with the other units it can be switched to.</summary>
    internal static PosProductDto ToDto(Product p) =>
        new(p.Id, p.Code, p.Barcode, p.Name, p.Unit, p.SellPrice, p.VatRate, p.StockQuantity, p.IsLowStock,
            Units: p.Units.Count == 0
                ? null
                : new PosUnitList(p.Units
                    .Select(u => new PosUnit(u.Name, u.Factor, u.Barcode, u.SellPrice))
                    .Prepend(new PosUnit(p.Unit, 1, p.Barcode, p.SellPrice))));

    private static PosProductDto ToScannedUnit(Product product, string text)
    {
        var dto = ToDto(product);
        return product.Units.FirstOrDefault(u => u.Barcode == text) is { } unit ? dto.InUnit(unit.Name)! : dto;
    }
}
