using GroceryPOS.Domain.Common;

namespace GroceryPOS.Domain.Catalog;

/// <summary>
/// A sellable item. Prices are VND and VAT-inclusive at the shelf (<see cref="SellPrice"/>);
/// <see cref="VatRate"/> is used to split out the tax portion on receipts and reports.
/// </summary>
public sealed class Product : AuditableEntity
{
    /// <summary>Most conversion units one product can have (lốc, thùng, kiện… – more only confuses the counter).</summary>
    public const int MaxUnits = 4;

    private readonly List<ProductUnit> _units = new();

    private Product()
    {
    }

    public Product(string code, string name, int categoryId, string unit, decimal costPrice, decimal sellPrice, decimal vatRate = Catalog.VatRate.None)
    {
        Code = Guard.NotEmpty(code, "product.code", "Mã sản phẩm không được để trống", 32).ToUpperInvariant();
        UpdateInfo(name, categoryId, unit);
        ChangePrices(costPrice, sellPrice);
        ChangeVatRate(vatRate);
        IsActive = true;
    }

    public string Code { get; private set; } = string.Empty;
    public string? Barcode { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public int CategoryId { get; private set; }
    public Category? Category { get; private set; }

    /// <summary>Base selling unit, e.g. "cái", "chai", "hộp", "kg". Stock and cost are kept in this unit.</summary>
    public string Unit { get; private set; } = string.Empty;

    /// <summary>Larger packs it is also sold in (đơn vị quy đổi), smallest first.</summary>
    public IReadOnlyList<ProductUnit> Units => _units;

    public decimal CostPrice { get; private set; }
    public decimal SellPrice { get; private set; }
    public decimal VatRate { get; private set; }

    public decimal StockQuantity { get; private set; }
    public decimal MinStockLevel { get; private set; }
    public bool IsActive { get; private set; }

    public bool IsLowStock => StockQuantity <= MinStockLevel;

    /// <summary>Gross margin per unit in VND (sell price minus cost).</summary>
    public decimal UnitMargin => SellPrice - CostPrice;

    /// <summary>VAT amount contained in a VAT-inclusive price.</summary>
    public decimal VatPortionOf(decimal grossAmount) =>
        VatRate == 0 ? 0 : Math.Round(grossAmount * VatRate / (100 + VatRate), 0, MidpointRounding.AwayFromZero);

    public void UpdateInfo(string name, int categoryId, string unit)
    {
        var newName = Guard.NotEmpty(name, "product.name", "Tên sản phẩm không được để trống", 200);
        if (categoryId <= 0)
        {
            throw new DomainException("product.category", "Vui lòng chọn danh mục.");
        }

        var baseUnit = Guard.NotEmpty(unit, "product.unit", "Đơn vị tính không được để trống", 20);
        if (FindUnit(baseUnit) is { } conversion)
        {
            throw new DomainException(
                "product.unit", $"\"{baseUnit}\" đang là đơn vị quy đổi (= {conversion.Factor} {Unit}) nên không thể làm đơn vị tính.");
        }

        Name = newName;
        CategoryId = categoryId;
        Unit = baseUnit;
    }

    /// <summary>The conversion unit called <paramref name="name"/>, or null (also for the base unit).</summary>
    public ProductUnit? FindUnit(string? name) => _units.FirstOrDefault(u => ProductUnit.SameName(u.Name, name));

    /// <summary>
    /// Replaces the conversion units; nothing changes when one is invalid. Returns false when they are already exactly
    /// these.
    /// </summary>
    public bool SetUnits(IEnumerable<ProductUnitSpec> specs)
    {
        ArgumentNullException.ThrowIfNull(specs);
        var units = specs.Select(s => new ProductUnit(s)).OrderBy(u => u.Factor).ToList();
        if (units.Count > MaxUnits)
        {
            throw new DomainException("product.unit", $"Mỗi sản phẩm có tối đa {MaxUnits} đơn vị quy đổi.");
        }

        for (var i = 0; i < units.Count; i++)
        {
            var unit = units[i];
            if (ProductUnit.SameName(unit.Name, Unit))
            {
                throw new DomainException("product.unit", $"\"{unit.Name}\" đã là đơn vị tính của sản phẩm.");
            }

            if (units.Take(i).Any(u => ProductUnit.SameName(u.Name, unit.Name)))
            {
                throw new DomainException("product.unit", $"Đơn vị \"{unit.Name}\" bị nhập hai lần.");
            }

            if (units.Take(i).FirstOrDefault(u => u.Factor == unit.Factor) is { } same)
            {
                throw new DomainException("product.unit", $"\"{same.Name}\" và \"{unit.Name}\" cùng bằng {unit.Factor} {Unit}.");
            }

            if (unit.Barcode is not null && (unit.Barcode == Barcode || units.Take(i).Any(u => u.Barcode == unit.Barcode)))
            {
                throw new DomainException("product.barcode", $"Mã vạch \"{unit.Barcode}\" bị dùng cho hai đơn vị của sản phẩm.");
            }
        }

        if (units.Select(u => u.ToSpec()).SequenceEqual(_units.OrderBy(u => u.Factor).Select(u => u.ToSpec())))
        {
            return false;
        }

        _units.Clear();
        _units.AddRange(units);
        return true;
    }

    public void SetBarcode(string? barcode)
    {
        var normalized = Catalog.Barcode.Normalize(barcode);
        if (normalized is not null && !Catalog.Barcode.IsValid(normalized))
        {
            throw new DomainException("product.barcode", "Mã vạch không hợp lệ.");
        }

        if (normalized is not null && _units.FirstOrDefault(u => u.Barcode == normalized) is { } unit)
        {
            throw new DomainException("product.barcode", $"Mã vạch \"{normalized}\" đang dùng cho đơn vị \"{unit.Name}\" của sản phẩm này.");
        }

        Barcode = normalized;
    }

    /// <summary>Changes prices; returns the previous values so callers can audit the change.</summary>
    public PriceChange ChangePrices(decimal costPrice, decimal sellPrice)
    {
        Guard.NotNegative(costPrice, "product.cost", "Giá nhập không được âm.");
        Guard.NotNegative(sellPrice, "product.price", "Giá bán không được âm.");

        var change = new PriceChange(CostPrice, SellPrice, costPrice, sellPrice);
        CostPrice = costPrice;
        SellPrice = sellPrice;
        return change;
    }

    /// <summary>
    /// Updates <see cref="CostPrice"/> to the moving weighted average after receiving
    /// <paramref name="quantity"/> units at <paramref name="unitCost"/> (giá vốn bình quân gia quyền).
    /// Must be called before the received quantity is added to stock. When the current stock is zero or
    /// negative, the new cost is simply the purchase cost. Returns the price change for auditing.
    /// </summary>
    public PriceChange ApplyPurchaseCost(decimal quantity, decimal unitCost)
    {
        if (quantity <= 0)
        {
            throw new DomainException("product.cost", "Số lượng nhập phải lớn hơn 0.");
        }

        Guard.NotNegative(unitCost, "product.cost", "Giá nhập không được âm.");
        var newCost = StockQuantity <= 0
            ? unitCost
            : Math.Round(((StockQuantity * CostPrice) + (quantity * unitCost)) / (StockQuantity + quantity), 0, MidpointRounding.AwayFromZero);
        return ChangePrices(newCost, SellPrice);
    }

    public void ChangeVatRate(decimal vatRate)
    {
        if (!Catalog.VatRate.IsAllowed(vatRate))
        {
            throw new DomainException("product.vat", "Thuế suất VAT không hợp lệ (0, 5, 8 hoặc 10%).");
        }

        VatRate = vatRate;
    }

    public void SetMinStockLevel(decimal level) =>
        MinStockLevel = Guard.NotNegative(level, "product.minstock", "Mức tồn tối thiểu không được âm.");

    /// <summary>
    /// Applies a stock movement (positive = in, negative = out). Stock may not go negative
    /// unless <paramref name="allowNegative"/> is set (e.g. selling before goods receipt is entered).
    /// An increase is always allowed: goods received after overselling bring a negative stock back up.
    /// </summary>
    public void AdjustStock(decimal delta, bool allowNegative = false)
    {
        var next = StockQuantity + delta;
        if (delta < 0 && next < 0 && !allowNegative)
        {
            throw new DomainException("product.stock", $"Không đủ tồn kho cho \"{Name}\" (còn {StockQuantity:0.##}).");
        }

        StockQuantity = next;
    }

    public void Activate() => IsActive = true;

    public void Deactivate() => IsActive = false;
}

public sealed record PriceChange(decimal OldCostPrice, decimal OldSellPrice, decimal NewCostPrice, decimal NewSellPrice)
{
    public bool HasChanged => OldCostPrice != NewCostPrice || OldSellPrice != NewSellPrice;
}
