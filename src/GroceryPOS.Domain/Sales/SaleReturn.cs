using GroceryPOS.Domain.Common;

namespace GroceryPOS.Domain.Sales;

/// <summary>
/// Quantity of one invoice line the customer brings back, and whether it can be put back on the shelf. When
/// <paramref name="BaseUnit"/> is given for a line sold by the pack, <paramref name="Quantity"/> counts single base
/// units (3 lon out of a thùng of 24) and the return line is recorded in that unit.
/// </summary>
public sealed record ReturnItem(SaleLine Line, decimal Quantity, bool Restock = true, string? BaseUnit = null)
{
    /// <summary>Whether single base units are returned from a line sold by the pack.</summary>
    public bool InBaseUnit => !string.IsNullOrWhiteSpace(BaseUnit) && Line.UnitFactor > 1;
}

/// <summary>
/// Customer return (phiếu trả hàng) against a completed invoice. Each line refunds its share of the
/// invoice line's final amount, so every discount given at the counter is honoured. Restocked lines go
/// back into stock at the cost recorded on the sale; damaged goods are refunded but not restocked.
/// <para>
/// A return is created complete: <see cref="Create"/> checks every rule, then records the returned
/// quantities on the sale. Stock and loyalty are applied by the application layer.
/// </para>
/// </summary>
public sealed class SaleReturn : AuditableEntity
{
    private readonly List<SaleReturnLine> _lines = new();

    private SaleReturn()
    {
    }

    private SaleReturn(string code, Sale sale, int userId, DateTimeOffset returnedAt, string reason, PaymentMethod refundMethod)
    {
        Code = Guard.NotEmpty(code, "return.code", "Số phiếu trả hàng không được để trống", 32).ToUpperInvariant();
        if (userId <= 0)
        {
            throw new DomainException("return.user", "Thiếu thông tin người lập phiếu.");
        }

        if (refundMethod is not (PaymentMethod.Cash or PaymentMethod.BankTransfer))
        {
            throw new DomainException("return.refund_method", "Chỉ hoàn tiền bằng tiền mặt hoặc chuyển khoản.");
        }

        SaleId = sale.Id;
        SaleCode = sale.Code;
        CustomerId = sale.CustomerId;
        UserId = userId;
        ReturnedAt = returnedAt;
        Reason = Guard.NotEmpty(reason, "return.reason", "Vui lòng nhập lý do trả hàng", 500);
        RefundMethod = refundMethod;
    }

    public string Code { get; private set; } = string.Empty;
    public int SaleId { get; private set; }
    public string SaleCode { get; private set; } = string.Empty;
    public int? CustomerId { get; private set; }
    public int UserId { get; private set; }
    public DateTimeOffset ReturnedAt { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public PaymentMethod RefundMethod { get; private set; }

    /// <summary>Loyalty points earned on the invoice that this return takes back from the customer.</summary>
    public int PointsReversed { get; private set; }

    /// <summary>Points redeemed on the invoice that are given back (only when the whole invoice is returned).</summary>
    public int PointsRestored { get; private set; }

    public IReadOnlyList<SaleReturnLine> Lines => _lines;

    /// <summary>Value refunded for the returned goods (VND): money handed back plus <see cref="DebtOffset"/>.</summary>
    public decimal RefundTotal => _lines.Sum(l => l.RefundAmount);

    /// <summary>Part of the refund set against the invoice's unpaid on-account amount (trừ vào công nợ) instead of paid out.</summary>
    public decimal DebtOffset { get; private set; }

    /// <summary>Money actually handed back to the customer in <see cref="RefundMethod"/>.</summary>
    public decimal MoneyRefunded => RefundTotal - DebtOffset;

    public decimal VatTotal => _lines.Sum(l => l.VatAmount);

    /// <summary>Cost value of the goods put back into stock.</summary>
    public decimal RestockedCost => _lines.Where(l => l.Restock).Sum(l => l.CostAmount);

    /// <summary>Cost value of returned goods that were written off instead of restocked.</summary>
    public decimal WrittenOffCost => _lines.Where(l => !l.Restock).Sum(l => l.CostAmount);

    public static SaleReturn Create(
        string code,
        Sale sale,
        int userId,
        DateTimeOffset returnedAt,
        string reason,
        PaymentMethod refundMethod,
        IReadOnlyList<ReturnItem> items,
        decimal maxDebtOffset = 0)
    {
        ArgumentNullException.ThrowIfNull(sale);
        ArgumentNullException.ThrowIfNull(items);

        // Constructor validates the header before the sale is touched.
        var result = new SaleReturn(code, sale, userId, returnedAt, reason, refundMethod);
        var (refunds, reversed, restored) = sale.RegisterReturn(items.Select(i => (i.Line, i.Quantity, i.InBaseUnit ? i.BaseUnit : null)).ToList());

        for (var i = 0; i < items.Count; i++)
        {
            result._lines.Add(new SaleReturnLine(items[i].Line, items[i].Quantity, refunds[i], items[i].Restock, items[i].InBaseUnit ? items[i].BaseUnit : null));
        }

        // An invoice sold on account is refunded first by cancelling what is still owed on it (capped by the
        // customer's current debt, passed in as maxDebtOffset); only the rest is handed back as money.
        if (maxDebtOffset > 0)
        {
            result.DebtOffset = sale.RegisterDebtOffset(Math.Min(maxDebtOffset, result.RefundTotal));
        }

        result.PointsReversed = reversed;
        result.PointsRestored = restored;
        return result;
    }
}
