using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Application.Purchasing;

/// <summary>
/// Pay part or all of a supplier's debt (phiếu chi). <paramref name="ExpectedDebt"/> is the debt the user saw when
/// deciding the amount; when set and the stored debt differs (a receipt on credit, a payment or a return recorded on
/// another machine meanwhile) the payment is refused with <see cref="SupplierDebtErrors.DebtChanged"/>.
/// </summary>
public sealed record SupplierPaymentRequest(
    int SupplierId,
    decimal Amount,
    PaymentMethod Method = PaymentMethod.Cash,
    string? Reference = null,
    string? Note = null,
    decimal? ExpectedDebt = null);

public sealed record SupplierPaymentDto(
    int Id,
    string Code,
    int SupplierId,
    string SupplierName,
    decimal Amount,
    PaymentMethod Method,
    string MethodName,
    DateTimeOffset PaidAt,
    string? Reference,
    string? Note,
    decimal DebtBefore,
    decimal DebtAfter,
    bool IsCancelled,
    DateTimeOffset? CancelledAt,
    string? CancelReason);

/// <summary>A supplier the store still owes money to (danh sách công nợ phải trả).</summary>
public sealed record SupplierPayableDto(int SupplierId, string Code, string Name, string? Phone, decimal DebtBalance);

/// <summary>What changed a supplier's debt. Values are not persisted.</summary>
public enum SupplierDebtEntryKind
{
    GoodsReceipt = 1,
    Payment = 2,
    PaymentCancelled = 3,
    SupplierReturn = 4,
}

public static class SupplierDebtLabels
{
    public static string Of(SupplierDebtEntryKind kind) => kind switch
    {
        SupplierDebtEntryKind.GoodsReceipt => "Nhập hàng",
        SupplierDebtEntryKind.Payment => "Thanh toán",
        SupplierDebtEntryKind.PaymentCancelled => "Hủy phiếu chi",
        SupplierDebtEntryKind.SupplierReturn => "Trả hàng",
        _ => kind.ToString(),
    };
}

/// <summary>One line of the supplier debt ledger (sổ chi tiết công nợ).</summary>
public sealed record SupplierDebtEntry(
    DateTimeOffset Timestamp,
    SupplierDebtEntryKind Kind,
    string KindName,
    string DocumentCode,
    string Description,
    decimal Increase,
    decimal Decrease,
    decimal Balance);

/// <summary>Supplier debt ledger for [From, To): opening balance, entries with running balance, closing balance.</summary>
public sealed record SupplierDebtLedgerDto(
    int SupplierId,
    string SupplierName,
    DateTimeOffset From,
    DateTimeOffset To,
    decimal OpeningBalance,
    decimal TotalIncrease,
    decimal TotalDecrease,
    decimal ClosingBalance,
    IReadOnlyList<SupplierDebtEntry> Entries);

/// <summary>
/// A goods receipt line as shown on the supplier return screen. Quantities and <see cref="LandedUnitCost"/> are in the
/// product's base unit; <see cref="ReceivedUnit"/> / <see cref="ReceivedUnitFactor"/> / <see cref="ReceivedUnitCost"/>
/// tell how it was received (2 thùng of 24 at 240.000 ₫), so a return in that pack is capped at its exact landed cost.
/// </summary>
public sealed record ReturnableReceiptLineDto(
    int ProductId,
    string ProductCode,
    string ProductName,
    string Unit,
    decimal ReceivedQuantity,
    decimal ReturnedQuantity,
    decimal StockQuantity,
    decimal LandedUnitCost,
    string? ReceivedUnit = null,
    int ReceivedUnitFactor = 1,
    decimal? ReceivedUnitCost = null)
{
    /// <summary>Most the supplier may credit for a unit holding <paramref name="factor"/> base units – as <c>GoodsReceiptLine.LandedCostOf</c>.</summary>
    public decimal LandedCostOf(int factor) =>
        factor == ReceivedUnitFactor && ReceivedUnitCost is { } exact
            ? exact
            : Math.Round(LandedUnitCost * factor, 0, MidpointRounding.AwayFromZero);

    public decimal RemainingQuantity => Math.Max(0, ReceivedQuantity - ReturnedQuantity);

    /// <summary>What can be returned now: limited by the receipt and by what is still in stock.</summary>
    public decimal MaxReturnable => Math.Max(0, Math.Min(RemainingQuantity, StockQuantity));
}

/// <summary>Completed goods receipt loaded on the supplier return screen.</summary>
public sealed record ReturnableReceiptDto(
    int ReceiptId,
    string Code,
    DateTimeOffset ReceiptDate,
    int SupplierId,
    string SupplierName,
    decimal SupplierDebtBalance,
    IReadOnlyList<ReturnableReceiptLineDto> Lines)
{
    public bool CanReturn => Lines.Any(l => l.MaxReturnable > 0);
}

/// <summary>
/// One product to return; <see cref="UnitPrice"/> null = landed cost of the receipt line (or current cost).
/// <see cref="Quantity"/> and <see cref="UnitPrice"/> are in <see cref="Unit"/> (null = base unit, or a pack such as "thùng");
/// <see cref="UnitFactor"/> is how many base units the screen believed the pack holds – the return is refused when the
/// product's pack was resized meanwhile.
/// </summary>
public sealed record SupplierReturnLineInput(int ProductId, decimal Quantity, decimal? UnitPrice = null, string? Unit = null, int? UnitFactor = null);

/// <summary>
/// Return goods to a supplier. <paramref name="ExpectedSupplierDebt"/> is the debt the settlement was worked out
/// against; when the stored debt differs (a receipt, payment or return on another machine meanwhile) the return is
/// refused with <see cref="SupplierDebtErrors.DebtChanged"/> instead of offsetting against an old figure.
/// </summary>
public sealed record CreateSupplierReturnRequest(
    int SupplierId,
    IReadOnlyList<SupplierReturnLineInput> Lines,
    string Reason,
    int? GoodsReceiptId = null,
    decimal RefundAmount = 0,
    PaymentMethod? RefundMethod = null,
    string? Note = null,
    decimal? ExpectedSupplierDebt = null);

public sealed record SupplierReturnLineDto(
    int ProductId,
    string ProductCode,
    string ProductName,
    string Unit,
    decimal Quantity,
    decimal UnitPrice,
    decimal Amount,
    decimal CostPrice,
    decimal CostValue,
    int UnitFactor = 1,
    string? BaseUnit = null)
{
    /// <summary>True when returned in a conversion unit (thùng, lốc…).</summary>
    public bool IsPack => UnitFactor > 1;

    /// <summary>Quantity in the base unit (what left the stock).</summary>
    public decimal BaseQuantity => Domain.Catalog.ProductUnit.ToBaseQuantity(Quantity, UnitFactor);

    /// <summary>"thùng (24 lon)" for a pack, the unit itself otherwise.</summary>
    public string UnitDisplay => IsPack ? $"{Unit} ({UnitFactor} {BaseUnit ?? "đv"})" : Unit;
}

public sealed record SupplierReturnDto(
    int Id,
    string Code,
    DateTimeOffset ReturnDate,
    int SupplierId,
    string SupplierName,
    string? GoodsReceiptCode,
    string Reason,
    string? Note,
    decimal Total,
    decimal RefundAmount,
    string? RefundMethodName,
    decimal DebtOffset,
    decimal CostValue,
    decimal CostDifference,
    IReadOnlyList<SupplierReturnLineDto> Lines);

/// <summary>Result of creating a supplier return: the slip, the supplier's new balance and stock after the return.</summary>
public sealed record SupplierReturnReceipt(
    SupplierReturnDto Return,
    decimal SupplierDebtBalance,
    IReadOnlyDictionary<int, decimal> StockAfter);

public sealed record SupplierReturnSummary(
    int Id,
    string Code,
    DateTimeOffset ReturnDate,
    int SupplierId,
    string SupplierName,
    string? GoodsReceiptCode,
    int LineCount,
    decimal Total,
    decimal RefundAmount,
    decimal DebtOffset);
