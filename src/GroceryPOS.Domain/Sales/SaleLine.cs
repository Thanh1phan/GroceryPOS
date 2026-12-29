using System.Globalization;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Common;

namespace GroceryPOS.Domain.Sales;

/// <summary>
/// One product on a sale. Product details and prices are snapshotted so later catalog changes
/// do not alter historical invoices. Prices are VAT-inclusive.
/// </summary>
public sealed class SaleLine : Entity
{
    /// <summary>Quantities support weighed goods (kg) with up to 3 decimals.</summary>
    public const int QuantityDecimals = 3;

    private SaleLine()
    {
    }

    /// <param name="unit">Conversion unit sold (thùng, lốc…); null for the product's base unit.</param>
    internal SaleLine(Product product, decimal quantity, ProductUnit? unit = null)
    {
        ProductId = product.Id;
        ProductCode = product.Code;
        ProductName = product.Name;
        Barcode = unit is null ? product.Barcode : unit.Barcode;
        Unit = unit?.Name ?? product.Unit;
        UnitFactor = unit?.Factor ?? 1;
        UnitPrice = unit?.SellPrice ?? product.SellPrice;
        UnitCost = product.CostPrice * UnitFactor;
        VatRate = product.VatRate;
        Discount = Discount.None;
        SetQuantity(quantity);
    }

    public int SaleId { get; private set; }
    public int ProductId { get; private set; }
    public string ProductCode { get; private set; } = string.Empty;
    public string ProductName { get; private set; } = string.Empty;
    public string? Barcode { get; private set; }

    /// <summary>Unit sold: the base unit, or a conversion unit such as "thùng".</summary>
    public string Unit { get; private set; } = string.Empty;

    /// <summary>Base units in one <see cref="Unit"/> (1 for the base unit).</summary>
    public int UnitFactor { get; private set; } = 1;

    /// <summary>Price of one <see cref="Unit"/>.</summary>
    public decimal UnitPrice { get; private set; }

    /// <summary>Cost of one <see cref="Unit"/>.</summary>
    public decimal UnitCost { get; private set; }
    public decimal VatRate { get; private set; }
    public decimal Quantity { get; private set; }
    public Discount Discount { get; private set; } = Discount.None;

    /// <summary>
    /// Taken off by a promotion (khuyến mãi) at the till, whole đồng; 0 when none. Worked out by the
    /// <see cref="Promotions.PromotionEngine"/> while the sale is a draft and kept with the invoice afterwards, so returns
    /// refund the promoted price.
    /// </summary>
    public decimal PromotionDiscount { get; private set; }

    /// <summary>The promotion this line took part in (snapshot: id, code and name at the time of sale).</summary>
    public int? PromotionId { get; private set; }

    public string? PromotionCode { get; private set; }

    public string? PromotionName { get; private set; }

    public bool HasPromotion => PromotionId is not null;

    /// <summary>Share of the invoice-level discount (and points redemption) allocated to this line at completion.</summary>
    public decimal AllocatedDiscount { get; private set; }

    /// <summary>
    /// Base units already taken back through customer returns (phiếu trả hàng). Kept in the base unit so a single
    /// can returned from a case sold by the case is recorded exactly (1 lon, not 0,042 thùng).
    /// </summary>
    public decimal ReturnedBaseQuantity { get; private set; }

    /// <summary>Amount already refunded for this line through customer returns.</summary>
    public decimal RefundedAmount { get; private set; }

    /// <summary>Quantity in the product's base unit: what leaves the stock.</summary>
    public decimal BaseQuantity => ProductUnit.ToBaseQuantity(Quantity, UnitFactor);

    /// <summary>Returned quantity in <see cref="Unit"/> (a fraction when single base units came back from a pack).</summary>
    public decimal ReturnedQuantity => UnitFactor == 1 ? ReturnedBaseQuantity : ReturnedBaseQuantity / UnitFactor;

    /// <summary>Base units that may still be returned.</summary>
    public decimal RemainingBaseQuantity => Math.Max(0, BaseQuantity - ReturnedBaseQuantity);

    /// <summary>What may still be returned, in <see cref="Unit"/> (a fraction when part of a pack came back).</summary>
    public decimal RemainingQuantity => UnitFactor == 1 ? RemainingBaseQuantity : RemainingBaseQuantity / UnitFactor;

    public bool IsFullyReturned => ReturnedBaseQuantity >= BaseQuantity;

    /// <summary>Price × quantity, rounded to whole đồng.</summary>
    public decimal GrossAmount => Money.Round(UnitPrice * Quantity);

    public decimal LineDiscountAmount => Discount.AmountOn(GrossAmount);

    /// <summary>Amount after the line discount and the promotion (before invoice-level discounts).</summary>
    public decimal NetAmount => GrossAmount - LineDiscountAmount - PromotionDiscount;

    /// <summary>Final amount the customer pays for this line, VAT included.</summary>
    public decimal FinalAmount => NetAmount - AllocatedDiscount;

    public decimal VatAmount => Money.VatPortionOf(FinalAmount, VatRate);

    public decimal CostAmount => Money.Round(UnitCost * Quantity);

    /// <summary>Gross profit excluding VAT: revenue net of VAT minus cost.</summary>
    public decimal Profit => FinalAmount - VatAmount - CostAmount;

    internal void SetQuantity(decimal quantity)
    {
        var rounded = Math.Round(quantity, QuantityDecimals, MidpointRounding.AwayFromZero);
        if (rounded <= 0)
        {
            throw new DomainException("sale.quantity", "Số lượng phải lớn hơn 0.");
        }

        if (rounded > 100_000)
        {
            throw new DomainException("sale.quantity", "Số lượng quá lớn.");
        }

        Quantity = rounded;
    }

    /// <summary>
    /// Refund for returning <paramref name="quantity"/> (in <see cref="Unit"/>, or in the base unit when
    /// <paramref name="inBaseUnit"/>): the share of <see cref="FinalAmount"/> (so line, invoice and points discounts are
    /// honoured). Returning the last remaining units refunds exactly what is left, so a fully returned line always
    /// refunds its final amount to the đồng.
    /// </summary>
    public decimal RefundFor(decimal quantity, bool inBaseUnit = false) => RefundForBase(ToReturnBase(quantity, inBaseUnit));

    /// <summary>Refund for returning <paramref name="baseQuantity"/> base units.</summary>
    public decimal RefundForBase(decimal baseQuantity)
    {
        var remainingRefund = FinalAmount - RefundedAmount;
        if (baseQuantity >= RemainingBaseQuantity)
        {
            return remainingRefund;
        }

        return BaseQuantity == 0 ? 0 : Math.Min(remainingRefund, Money.Round(FinalAmount * baseQuantity / BaseQuantity));
    }

    /// <summary>Records a validated return of <paramref name="baseQuantity"/> base units and returns its refund.</summary>
    internal decimal RegisterReturnBase(decimal baseQuantity)
    {
        var refund = RefundForBase(baseQuantity);
        ReturnedBaseQuantity += baseQuantity;
        RefundedAmount += refund;
        return refund;
    }

    /// <summary>
    /// Validates a return quantity (in <see cref="Unit"/>, or in the base unit when <paramref name="baseUnit"/> is given)
    /// and returns it in base units, rounded to <see cref="QuantityDecimals"/>.
    /// </summary>
    /// <param name="baseUnit">Name of the product's base unit when single units are returned from a pack (lon from a thùng).</param>
    internal decimal EnsureReturnable(decimal quantity, string? baseUnit = null)
    {
        var inBaseUnit = !string.IsNullOrWhiteSpace(baseUnit) && UnitFactor > 1;
        var rounded = Math.Round(quantity, QuantityDecimals, MidpointRounding.AwayFromZero);
        if (rounded <= 0)
        {
            throw new DomainException("return.quantity", "Số lượng trả phải lớn hơn 0.");
        }

        var baseQuantity = ToReturnBase(rounded, inBaseUnit);
        if (baseQuantity > RemainingBaseQuantity)
        {
            throw new DomainException("return.quantity", RemainingBaseQuantity == 0
                ? $"\"{ProductName}\" đã được trả hết."
                : $"\"{ProductName}\" chỉ còn có thể trả tối đa {DescribeRemaining(inBaseUnit ? baseUnit : null)}.");
        }

        return baseQuantity;
    }

    /// <summary>Converts a return quantity to base units (rounded to <see cref="QuantityDecimals"/>).</summary>
    public decimal ToReturnBase(decimal quantity, bool inBaseUnit) =>
        inBaseUnit || UnitFactor == 1
            ? Math.Round(quantity, QuantityDecimals, MidpointRounding.AwayFromZero)
            : ProductUnit.ToBaseQuantity(Math.Round(quantity, QuantityDecimals, MidpointRounding.AwayFromZero), UnitFactor);

    private string DescribeRemaining(string? baseUnit)
    {
        static string Qty(decimal value) => value.ToString("0.###", CultureInfo.InvariantCulture);
        if (baseUnit is not null)
        {
            return $"{Qty(RemainingBaseQuantity)} {baseUnit}";
        }

        if (UnitFactor == 1 || RemainingBaseQuantity % UnitFactor == 0)
        {
            return $"{Qty(RemainingQuantity)} {Unit}";
        }

        var packs = Math.Floor(RemainingBaseQuantity / UnitFactor);
        var loose = RemainingBaseQuantity - (packs * UnitFactor);
        return packs > 0
            ? $"{Qty(packs)} {Unit} và {Qty(loose)} đơn vị lẻ – phần lẻ hãy trả theo đơn vị lẻ"
            : $"{Qty(loose)} đơn vị lẻ (chưa đủ 1 {Unit}) – hãy trả theo đơn vị lẻ";
    }

    internal void SetDiscount(Discount discount) => Discount = discount ?? Discount.None;

    internal void SetAllocatedDiscount(decimal amount) => AllocatedDiscount = amount;

    internal void SetPromotion(decimal discount, int? promotionId, string? code, string? name)
    {
        if (discount < 0 || discount != Money.Round(discount) || discount > GrossAmount - LineDiscountAmount)
        {
            throw new DomainException("sale.promotion", $"Khuyến mãi của \"{ProductName}\" không hợp lệ.");
        }

        PromotionDiscount = promotionId is null ? 0 : discount;
        PromotionId = promotionId;
        PromotionCode = promotionId is null ? null : code;
        PromotionName = promotionId is null ? null : name;
    }
}
