using GroceryPOS.Domain.Purchasing;

namespace GroceryPOS.Application.Purchasing;

/// <summary>
/// One product to receive. <see cref="Quantity"/> and <see cref="UnitCost"/> (supplier price before discounts) are in
/// <see cref="Unit"/>: null for the base unit, or a conversion unit such as "thùng". <see cref="UnitFactor"/> is how many
/// base units the editor believed that unit holds – a save is refused when the product's pack was resized meanwhile.
/// <see cref="NewSellPrice"/> optionally updates the base unit's shelf price when the receipt is completed (needs <c>prices.change</c>).
/// <see cref="LotNumber"/> / <see cref="ExpiryDate"/> (số lô / hạn sử dụng) open a stock lot on completion; an expiry
/// date before today is refused.
/// </summary>
public sealed record GoodsReceiptLineInput(
    int ProductId,
    decimal Quantity,
    decimal UnitCost,
    decimal DiscountAmount = 0,
    decimal? NewSellPrice = null,
    string? Unit = null,
    int? UnitFactor = null,
    string? LotNumber = null,
    DateOnly? ExpiryDate = null);

/// <summary>Creates (<see cref="Id"/> null) or replaces the content of a draft goods receipt.</summary>
public sealed record SaveGoodsReceiptRequest(
    int? Id,
    int SupplierId,
    IReadOnlyList<GoodsReceiptLineInput> Lines,
    decimal DiscountAmount = 0,
    decimal PaidAmount = 0,
    string? SupplierInvoiceNo = null,
    string? Note = null);

public sealed record GoodsReceiptLineDto(
    int ProductId,
    string ProductCode,
    string ProductName,
    string Unit,
    decimal Quantity,
    decimal UnitCost,
    decimal DiscountAmount,
    decimal AllocatedDiscount,
    decimal FinalAmount,
    decimal EffectiveUnitCost,
    decimal? NewSellPrice,
    int UnitFactor = 1,
    string? BaseUnit = null,
    string? LotNumber = null,
    DateOnly? ExpiryDate = null)
{
    /// <summary>True when the line was received in a conversion unit (thùng, lốc…).</summary>
    public bool IsPack => UnitFactor > 1;

    /// <summary>Quantity in the base unit (what entered or will enter the stock).</summary>
    public decimal BaseQuantity => Domain.Catalog.ProductUnit.ToBaseQuantity(Quantity, UnitFactor);

    /// <summary>Landed cost of one base unit.</summary>
    public decimal EffectiveBaseUnitCost => UnitFactor == 1 || BaseQuantity == 0
        ? EffectiveUnitCost
        : Math.Round(FinalAmount / BaseQuantity, 0, MidpointRounding.AwayFromZero);

    /// <summary>"thùng (24 lon)" for a pack, the unit itself otherwise.</summary>
    public string UnitDisplay => IsPack ? $"{Unit} ({UnitFactor} {BaseUnit ?? "đv"})" : Unit;
}

public sealed record GoodsReceiptDto(
    int Id,
    string Code,
    GoodsReceiptStatus Status,
    string StatusName,
    DateTimeOffset ReceiptDate,
    int SupplierId,
    string SupplierName,
    string? SupplierInvoiceNo,
    string? Note,
    decimal Subtotal,
    decimal DiscountAmount,
    decimal Total,
    decimal PaidAmount,
    decimal DebtAmount,
    DateTimeOffset? CompletedAt,
    string? CancelReason,
    IReadOnlyList<GoodsReceiptLineDto> Lines);

public sealed record GoodsReceiptSummary(
    int Id,
    string Code,
    DateTimeOffset ReceiptDate,
    GoodsReceiptStatus Status,
    string StatusName,
    int SupplierId,
    string SupplierName,
    int LineCount,
    decimal Total,
    decimal PaidAmount,
    decimal DebtAmount);

/// <summary>Effect of one completed line on its product.</summary>
public sealed record GoodsReceiptPostedLine(
    int ProductId,
    string ProductCode,
    string ProductName,
    decimal Quantity,
    decimal StockAfter,
    decimal OldCostPrice,
    decimal NewCostPrice,
    decimal SellPrice,
    bool SellPriceChanged)
{
    /// <summary>Selling at or below the new average cost – the UI should warn the user to review the price.</summary>
    public bool IsBelowCost => SellPrice <= NewCostPrice;
}

public sealed record GoodsReceiptCompletion(
    string Code,
    decimal Total,
    decimal PaidAmount,
    decimal DebtAmount,
    decimal SupplierDebtBalance,
    IReadOnlyList<GoodsReceiptPostedLine> Lines)
{
    public IEnumerable<GoodsReceiptPostedLine> BelowCostLines => Lines.Where(l => l.IsBelowCost);
}

/// <summary>Low-stock product with a suggested order quantity (up to twice the minimum level).</summary>
public sealed record ReorderSuggestion(
    int ProductId,
    string ProductCode,
    string ProductName,
    string Unit,
    decimal StockQuantity,
    decimal MinStockLevel,
    decimal SuggestedQuantity,
    decimal LastCostPrice)
{
    public decimal EstimatedAmount => Math.Round(SuggestedQuantity * LastCostPrice, 0, MidpointRounding.AwayFromZero);
}

/// <summary>
/// What a supplier last charged for a product in one unit (<see cref="Unit"/> as written on the receipt line, holding
/// <see cref="UnitFactor"/> base units): the price before discounts on the newest completed receipt. The goods receipt
/// editor pre-fills it instead of the current cost, so a case bought at 235.000 ₫ last time starts at 235.000 ₫.
/// </summary>
public sealed record SupplierPrice(
    int ProductId,
    string Unit,
    int UnitFactor,
    decimal UnitCost,
    string ReceiptCode,
    DateTimeOffset ReceivedAt)
{
    /// <summary>The price is for a conversion unit (thùng, lốc…).</summary>
    public bool IsPack => UnitFactor > 1;
}
