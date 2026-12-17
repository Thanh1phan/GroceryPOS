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

    /// <summary>Share of the invoice-level discount (and points redemption) allocated to this line at completion.</summary>
    public decimal AllocatedDiscount { get; private set; }

    /// <summary>Quantity already taken back through customer returns (phiếu trả hàng).</summary>
    public decimal ReturnedQuantity { get; private set; }

    /// <summary>Amount already refunded for this line through customer returns.</summary>
    public decimal RefundedAmount { get; private set; }

    /// <summary>Quantity in the product's base unit: what leaves the stock.</summary>
    public decimal BaseQuantity => ProductUnit.ToBaseQuantity(Quantity, UnitFactor);

    public decimal RemainingQuantity => Quantity - ReturnedQuantity;

    public bool IsFullyReturned => ReturnedQuantity >= Quantity;

    /// <summary>Price × quantity, rounded to whole đồng.</summary>
    public decimal GrossAmount => Money.Round(UnitPrice * Quantity);

    public decimal LineDiscountAmount => Discount.AmountOn(GrossAmount);

    /// <summary>Amount after the line discount (before invoice-level discounts).</summary>
    public decimal NetAmount => GrossAmount - LineDiscountAmount;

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
    /// Refund for returning <paramref name="quantity"/> units: the share of <see cref="FinalAmount"/>
    /// (so line, invoice and points discounts are honoured). Returning the last remaining units refunds
    /// exactly what is left, so a fully returned line always refunds its final amount to the đồng.
    /// </summary>
    public decimal RefundFor(decimal quantity)
    {
        var remainingRefund = FinalAmount - RefundedAmount;
        if (quantity >= RemainingQuantity)
        {
            return remainingRefund;
        }

        return Math.Min(remainingRefund, Money.Round(FinalAmount * quantity / Quantity));
    }

    internal decimal RegisterReturn(decimal quantity)
    {
        var rounded = EnsureReturnable(quantity);
        var refund = RefundFor(rounded);
        ReturnedQuantity += rounded;
        RefundedAmount += refund;
        return refund;
    }

    /// <summary>Validates a return quantity and returns it rounded to <see cref="QuantityDecimals"/>.</summary>
    internal decimal EnsureReturnable(decimal quantity)
    {
        var rounded = Math.Round(quantity, QuantityDecimals, MidpointRounding.AwayFromZero);
        if (rounded <= 0)
        {
            throw new DomainException("return.quantity", "Số lượng trả phải lớn hơn 0.");
        }

        if (rounded > RemainingQuantity)
        {
            throw new DomainException(
                "return.quantity",
                RemainingQuantity == 0
                    ? $"\"{ProductName}\" đã được trả hết."
                    : $"\"{ProductName}\" chỉ còn có thể trả tối đa {RemainingQuantity.ToString("0.###", CultureInfo.InvariantCulture)} {Unit}.");
        }

        return rounded;
    }

    internal void SetDiscount(Discount discount) => Discount = discount ?? Discount.None;

    internal void SetAllocatedDiscount(decimal amount) => AllocatedDiscount = amount;
}
