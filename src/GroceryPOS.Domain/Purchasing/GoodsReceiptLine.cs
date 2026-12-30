using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Inventory;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Domain.Purchasing;

/// <summary>
/// One product on a goods receipt. Product code/name/unit are snapshotted for printing history.
/// Quantity and purchase cost are in the unit received: the product's base unit or one of its conversion units
/// (a "thùng" of 24 "lon"), whose factor is snapshotted in <see cref="UnitFactor"/>. Stock and the moving-average
/// cost always move in the base unit (<see cref="BaseQuantity"/>, <see cref="EffectiveBaseUnitCost"/>).
/// </summary>
public sealed class GoodsReceiptLine : Entity
{
    public const int QuantityDecimals = 3;

    private GoodsReceiptLine()
    {
    }

    /// <param name="unit">Conversion unit received (thùng, lốc…); null for the product's base unit.</param>
    internal GoodsReceiptLine(Product product, decimal quantity, decimal unitCost, decimal discountAmount, decimal? newSellPrice, ProductUnit? unit = null)
    {
        ProductId = product.Id;
        ProductCode = product.Code;
        ProductName = product.Name;
        Unit = unit?.Name ?? product.Unit;
        UnitFactor = unit?.Factor ?? 1;
        BaseUnit = unit is null ? null : product.Unit;
        Update(quantity, unitCost, discountAmount, newSellPrice);
    }

    public int GoodsReceiptId { get; private set; }
    public int ProductId { get; private set; }
    public string ProductCode { get; private set; } = string.Empty;
    public string ProductName { get; private set; } = string.Empty;

    /// <summary>Unit received: the base unit, or a conversion unit such as "thùng".</summary>
    public string Unit { get; private set; } = string.Empty;

    /// <summary>Base units in one <see cref="Unit"/> (1 for the base unit), as it was when the line was entered.</summary>
    public int UnitFactor { get; private set; } = 1;

    /// <summary>The product's base unit when received in a pack ("lon" for a thùng); null for the base unit.</summary>
    public string? BaseUnit { get; private set; }

    /// <summary>Quantity in <see cref="Unit"/>.</summary>
    public decimal Quantity { get; private set; }

    /// <summary>Supplier's price of one <see cref="Unit"/> before discounts.</summary>
    public decimal UnitCost { get; private set; }

    /// <summary>Line discount in VND (chiết khấu dòng).</summary>
    public decimal DiscountAmount { get; private set; }

    /// <summary>Optional new shelf price of the base unit applied to the product when the receipt is completed.</summary>
    public decimal? NewSellPrice { get; private set; }

    /// <summary>Supplier's lot number (số lô), upper-cased; null when not written.</summary>
    public string? LotNumber { get; private set; }

    /// <summary>Hạn sử dụng of the goods on this line; null when the product has none or it was not written.</summary>
    public DateOnly? ExpiryDate { get; private set; }

    /// <summary>The line opens a <see cref="StockLot"/> when completed.</summary>
    public bool HasLot => LotNumber is not null || ExpiryDate is not null;

    /// <summary>Share of the receipt-level discount, allocated when the receipt changes.</summary>
    public decimal AllocatedDiscount { get; private set; }

    public decimal GrossAmount => Money.Round(UnitCost * Quantity);

    public decimal NetAmount => GrossAmount - DiscountAmount;

    /// <summary>What this line finally costs the store, after all discounts.</summary>
    public decimal FinalAmount => NetAmount - AllocatedDiscount;

    /// <summary>Landed cost of one <see cref="Unit"/> after discounts.</summary>
    public decimal EffectiveUnitCost => Money.Round(FinalAmount / Quantity);

    /// <summary>True when received in a conversion unit rather than the base unit.</summary>
    public bool IsPack => UnitFactor > 1;

    /// <summary>Quantity in the product's base unit: what enters the stock.</summary>
    public decimal BaseQuantity => ProductUnit.ToBaseQuantity(Quantity, UnitFactor);

    /// <summary>Landed cost of one base unit – the cost that enters the moving average.</summary>
    public decimal EffectiveBaseUnitCost => UnitFactor == 1 ? EffectiveUnitCost : Money.Round(FinalAmount / BaseQuantity);

    /// <summary>
    /// Landed cost of a unit holding <paramref name="factor"/> base units – the most a supplier return may credit per
    /// such unit. The line's own unit keeps its exact landed cost; any other is priced from the cost per base unit.
    /// </summary>
    public decimal LandedCostOf(int factor) =>
        factor == UnitFactor ? EffectiveUnitCost : Money.Round(EffectiveBaseUnitCost * factor);

    internal void Update(decimal quantity, decimal unitCost, decimal discountAmount, decimal? newSellPrice)
    {
        var rounded = Math.Round(quantity, QuantityDecimals, MidpointRounding.AwayFromZero);
        if (rounded <= 0)
        {
            throw new DomainException("receipt.quantity", $"Số lượng nhập của \"{ProductName}\" phải lớn hơn 0.");
        }

        if (rounded > 1_000_000)
        {
            throw new DomainException("receipt.quantity", $"Số lượng nhập của \"{ProductName}\" quá lớn.");
        }

        Guard.NotNegative(unitCost, "receipt.cost", $"Giá nhập của \"{ProductName}\" không được âm.");
        Guard.NotNegative(discountAmount, "receipt.discount", $"Chiết khấu của \"{ProductName}\" không được âm.");
        if (newSellPrice is { } price)
        {
            Guard.NotNegative(price, "receipt.price", $"Giá bán mới của \"{ProductName}\" không được âm.");
        }

        // Validate everything before assigning so a rejected edit leaves the line unchanged.
        var cost = Money.Round(unitCost);
        var discount = Money.Round(discountAmount);
        if (discount > Money.Round(cost * rounded))
        {
            throw new DomainException("receipt.discount", $"Chiết khấu của \"{ProductName}\" vượt quá thành tiền.");
        }

        Quantity = rounded;
        UnitCost = cost;
        DiscountAmount = discount;
        NewSellPrice = newSellPrice is { } p ? Money.Round(p) : null;
    }

    /// <summary>Sets the lot number and expiry date (both optional); the rules are <see cref="StockLot"/>'s.</summary>
    internal void SetLot(string? lotNumber, DateOnly? expiryDate)
    {
        var number = StockLot.NormalizeLotNumber(lotNumber);
        ExpiryDate = StockLot.ValidateExpiry(expiryDate);
        LotNumber = number;
    }

    internal void SetAllocatedDiscount(decimal amount) => AllocatedDiscount = amount;
}
