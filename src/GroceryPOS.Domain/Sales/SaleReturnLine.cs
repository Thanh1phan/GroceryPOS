using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Common;

namespace GroceryPOS.Domain.Sales;

/// <summary>One returned product, snapshotted from the invoice line it comes from.</summary>
public sealed class SaleReturnLine : Entity
{
    private SaleReturnLine()
    {
    }

    /// <param name="baseUnit">
    /// Set when single base units are returned from a line sold by the pack: the return line is then recorded in the
    /// base unit (factor 1) at the cost of one base unit.
    /// </param>
    internal SaleReturnLine(SaleLine line, decimal quantity, decimal refundAmount, bool restock, string? baseUnit = null)
    {
        var inBaseUnit = !string.IsNullOrWhiteSpace(baseUnit) && line.UnitFactor > 1;
        SaleLineId = line.Id;
        ProductId = line.ProductId;
        ProductCode = line.ProductCode;
        ProductName = line.ProductName;
        Unit = inBaseUnit ? baseUnit!.Trim() : line.Unit;
        UnitFactor = inBaseUnit ? 1 : line.UnitFactor;
        VatRate = line.VatRate;
        UnitCost = inBaseUnit
            ? Math.Round(line.UnitCost / line.UnitFactor, SaleLine.QuantityDecimals, MidpointRounding.AwayFromZero)
            : line.UnitCost;
        Quantity = Math.Round(quantity, SaleLine.QuantityDecimals, MidpointRounding.AwayFromZero);
        RefundAmount = refundAmount;
        Restock = restock;
    }

    public int SaleReturnId { get; private set; }
    public int SaleLineId { get; private set; }
    public int ProductId { get; private set; }
    public string ProductCode { get; private set; } = string.Empty;
    public string ProductName { get; private set; } = string.Empty;
    public string Unit { get; private set; } = string.Empty;

    /// <summary>Base units in one <see cref="Unit"/>, as on the invoice line.</summary>
    public int UnitFactor { get; private set; } = 1;

    public decimal VatRate { get; private set; }

    /// <summary>Cost price recorded on the invoice line, used to value restocked or written-off goods.</summary>
    public decimal UnitCost { get; private set; }

    public decimal Quantity { get; private set; }

    /// <summary>Quantity in the product's base unit: what goes back into stock.</summary>
    public decimal BaseQuantity => ProductUnit.ToBaseQuantity(Quantity, UnitFactor);

    /// <summary>Cost of one base unit, for the stock ledger.</summary>
    public decimal BaseUnitCost => UnitCost / UnitFactor;

    /// <summary>Amount refunded for this line, VAT included.</summary>
    public decimal RefundAmount { get; private set; }

    /// <summary>False when the goods are damaged/expired and are written off instead of going back on the shelf.</summary>
    public bool Restock { get; private set; }

    public decimal VatAmount => Money.VatPortionOf(RefundAmount, VatRate);

    public decimal CostAmount => Money.Round(UnitCost * Quantity);
}
