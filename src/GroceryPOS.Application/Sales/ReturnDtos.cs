using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Application.Sales;

/// <summary>An invoice line as shown on the return screen.</summary>
public sealed record ReturnableLineDto(
    int SaleLineId,
    int ProductId,
    string ProductCode,
    string ProductName,
    string Unit,
    decimal SoldQuantity,
    decimal ReturnedQuantity,
    decimal RemainingQuantity,
    decimal FinalAmount,
    decimal RemainingRefund,
    int UnitFactor = 1,
    string? BaseUnit = null,
    decimal? RemainingBase = null)
{
    /// <summary>Approximate refund per unit (final amount ÷ quantity), for display only.</summary>
    public decimal UnitRefund => SoldQuantity == 0 ? 0 : Money.Round(FinalAmount / SoldQuantity);

    /// <summary>Base units sold on the line (24 lon for 1 thùng).</summary>
    public decimal SoldBaseQuantity => ProductUnit.ToBaseQuantity(SoldQuantity, UnitFactor);

    /// <summary>Base units that may still be returned (exact, also after single cans came back from a case).</summary>
    public decimal RemainingBaseQuantity => RemainingBase ?? ProductUnit.ToBaseQuantity(RemainingQuantity, UnitFactor);

    /// <summary>Base units already returned.</summary>
    public decimal ReturnedBaseQuantity => Math.Max(0, SoldBaseQuantity - RemainingBaseQuantity);

    /// <summary>Whether single base units (lon) may be returned from this line sold by the pack (thùng).</summary>
    public bool CanReturnInBaseUnit => UnitFactor > 1 && !string.IsNullOrWhiteSpace(BaseUnit);
}

/// <summary>Invoice loaded on the return screen after scanning or typing its code.</summary>
public sealed record ReturnableSaleDto(
    int SaleId,
    string Code,
    DateTimeOffset SaleDate,
    int? CustomerId,
    string? CustomerName,
    decimal Total,
    decimal RefundedTotal,
    int PointsEarned,
    int PointsRedeemed,
    bool IsWithinReturnWindow,
    bool CanReturn,
    IReadOnlyList<ReturnableLineDto> Lines,
    int PointsReversed = 0,
    bool RedeemedPointsRestored = false)
{
    /// <summary>Whether every unit of the invoice has already been returned.</summary>
    public bool IsFullyReturned => Lines.All(l => l.RemainingQuantity <= 0);
}

/// <summary>
/// One line to return: quantity, and whether the goods go back on the shelf (false = damaged, written off). With
/// <paramref name="InBaseUnit"/> the quantity counts single base units of a line sold by the pack (3 lon from a thùng).
/// </summary>
public sealed record ReturnLineInput(int SaleLineId, decimal Quantity, bool Restock = true, bool InBaseUnit = false);

public sealed record CreateReturnRequest(
    int SaleId,
    IReadOnlyList<ReturnLineInput> Lines,
    string Reason,
    PaymentMethod RefundMethod = PaymentMethod.Cash);

/// <summary>One returned product on the return slip.</summary>
public sealed record ReturnedLineDto(
    string ProductCode,
    string ProductName,
    string Unit,
    decimal Quantity,
    decimal RefundAmount,
    bool Restock);

/// <summary>Outcome of a return, for the success dialog and the return slip.</summary>
public sealed record ReturnReceipt(
    int ReturnId,
    string Code,
    string SaleCode,
    DateTimeOffset ReturnedAt,
    decimal RefundTotal,
    PaymentMethod RefundMethod,
    int PointsReversed,
    int PointsRestored,
    int? CustomerPointsBalance,
    bool SaleFullyReturned,
    decimal WrittenOffCost,
    IReadOnlyList<ReturnedLineDto> Lines,
    string Reason,
    string? CustomerName,
    decimal DebtOffset = 0,
    decimal? CustomerDebtBalance = null)
{
    /// <summary>Money handed back in <see cref="RefundMethod"/>: the refund less what was set against the customer's debt.</summary>
    public decimal MoneyRefunded => RefundTotal - DebtOffset;
}

/// <summary>Return history entry for an invoice.</summary>
public sealed record SaleReturnSummaryDto(
    int Id,
    string Code,
    DateTimeOffset ReturnedAt,
    decimal RefundTotal,
    PaymentMethod RefundMethod,
    string Reason,
    int LineCount);
