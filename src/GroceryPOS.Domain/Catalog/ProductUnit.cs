using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Domain.Catalog;

/// <summary>
/// A larger pack a product is also sold in (đơn vị quy đổi): "thùng" = 24 "lon", with its own barcode and price.
/// Stock is always kept in the product's base unit (<see cref="Product.Unit"/>).
/// </summary>
public sealed class ProductUnit : Entity
{
    public const int NameMaxLength = 20;
    public const int MaxFactor = 10_000;

    private ProductUnit()
    {
    }

    internal ProductUnit(ProductUnitSpec spec)
    {
        Name = Guard.NotEmpty(spec.Name, "product.unit", "Tên đơn vị quy đổi không được để trống", NameMaxLength);
        if (spec.Factor < 2 || spec.Factor > MaxFactor)
        {
            throw new DomainException("product.unit", $"Số lượng quy đổi của \"{Name}\" phải từ 2 đến {MaxFactor}.");
        }

        Factor = spec.Factor;
        SellPrice = Guard.NotNegative(spec.SellPrice, "product.price", $"Giá bán của \"{Name}\" không được âm.");
        Barcode = Catalog.Barcode.Normalize(spec.Barcode);
        if (Barcode is not null && !Catalog.Barcode.IsValid(Barcode))
        {
            throw new DomainException("product.barcode", $"Mã vạch của \"{Name}\" không hợp lệ.");
        }
    }

    public int ProductId { get; private set; }

    /// <summary>"lốc", "thùng"… – unique within the product and different from its base unit.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>How many base units one of this unit holds. Whole, so stock in the base unit stays exact.</summary>
    public int Factor { get; private set; }

    public string? Barcode { get; private set; }

    /// <summary>VAT-inclusive price of one whole unit (usually below factor × base price).</summary>
    public decimal SellPrice { get; private set; }

    public ProductUnitSpec ToSpec() => new(Name, Factor, SellPrice, Barcode);

    /// <summary>True when <paramref name="name"/> means the same unit (case and outer spaces ignored).</summary>
    public static bool SameName(string? a, string? b) =>
        string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Converts a quantity of a unit holding <paramref name="factor"/> base units into base units. Quantities carry
    /// three decimals, so one can out of a case of 24 is typed as 0,042 (= 1,008 cans): a result that is whole within
    /// that precision is taken as whole, otherwise stock would drift by fractions of a can.
    /// </summary>
    public static decimal ToBaseQuantity(decimal quantity, int factor)
    {
        if (factor == 1)
        {
            return quantity;
        }

        var exact = quantity * factor;
        var whole = Math.Round(exact, 0, MidpointRounding.AwayFromZero);
        var precision = 0.0005m * factor;
        return whole != 0 && Math.Abs(exact - whole) <= precision
            ? whole
            : Math.Round(exact, SaleLine.QuantityDecimals, MidpointRounding.AwayFromZero);
    }
}

/// <summary>What <see cref="Product.SetUnits"/> needs to know about one conversion unit.</summary>
public sealed record ProductUnitSpec(string Name, int Factor, decimal SellPrice, string? Barcode = null);
