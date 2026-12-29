using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Application.Sales;

/// <summary>Discount as entered at the counter: a percentage or a VND amount.</summary>
public sealed record DiscountInput(DiscountKind Kind, decimal Value)
{
    public static DiscountInput Percent(decimal percent) => new(DiscountKind.Percent, percent);

    public static DiscountInput Amount(decimal amount) => new(DiscountKind.Amount, amount);

    public bool IsNone => Kind == DiscountKind.None || Value == 0;

    internal Discount ToDomain() => Kind switch
    {
        DiscountKind.Percent => Discount.Percent(Value),
        DiscountKind.Amount => Discount.Amount(Value),
        _ => Discount.None,
    };
}

/// <param name="Unit">Conversion unit sold ("thùng"); null for the product's base unit.</param>
public sealed record CheckoutLine(int ProductId, decimal Quantity, DiscountInput? Discount = null, string? Unit = null);

public sealed record PaymentInput(PaymentMethod Method, decimal Amount, string? Reference = null);

/// <summary>
/// Everything the POS screen sends when the cashier presses "Thanh toán". <paramref name="OnAccountAmount"/> is the part
/// of the total put on the customer's account (bán ghi nợ, needs <c>sales.credit</c> and a customer with enough credit
/// left); payments plus that amount must then equal the total exactly. <paramref name="ExpectedTotal"/> is the total
/// the till showed (promotions included): when the invoice comes out different – a promotion's hours ended, a price
/// changed – nothing is saved and <see cref="SaleErrors.TotalChanged"/> is returned.
/// </summary>
public sealed record CheckoutRequest(
    IReadOnlyList<CheckoutLine> Lines,
    IReadOnlyList<PaymentInput> Payments,
    int? CustomerId = null,
    DiscountInput? InvoiceDiscount = null,
    int PointsToRedeem = 0,
    string? Note = null,
    decimal OnAccountAmount = 0,
    decimal? ExpectedTotal = null)
{
    public bool HasDiscounts =>
        (InvoiceDiscount is { IsNone: false }) || Lines.Any(l => l.Discount is { IsNone: false });
}

/// <summary>Product that is at or below its minimum stock level after a sale.</summary>
public sealed record LowStockAlert(int ProductId, string ProductCode, string ProductName, decimal StockQuantity, decimal MinStockLevel);

/// <summary>Outcome of a completed checkout, used for the success toast and the receipt.</summary>
public sealed record CheckoutReceipt(
    int SaleId,
    string Code,
    DateTimeOffset CompletedAt,
    decimal Total,
    decimal AmountPaid,
    decimal Change,
    decimal TotalDiscount,
    decimal VatTotal,
    int PointsEarned,
    int PointsRedeemed,
    int? CustomerPointsBalance,
    IReadOnlyList<LowStockAlert> LowStockAlerts,
    decimal OnAccountAmount = 0,
    decimal? CustomerDebtBalance = null,
    decimal PromotionDiscount = 0);

/// <summary>
/// Compact product info for the POS quick search / barcode scan, in the unit being sold: <see cref="Unit"/>,
/// <see cref="Barcode"/> and <see cref="SellPrice"/> belong to that unit, <see cref="StockQuantity"/> is always in
/// <see cref="BaseUnitName"/>. <see cref="InUnit"/> switches to another unit of <see cref="Units"/>.
/// </summary>
public sealed record PosProductDto(
    int Id,
    string Code,
    string? Barcode,
    string Name,
    string Unit,
    decimal SellPrice,
    decimal VatRate,
    decimal StockQuantity,
    bool IsLowStock,
    int UnitFactor = 1,
    PosUnitList? Units = null)
{
    /// <summary>More than one unit to choose from at the counter.</summary>
    public bool HasUnits => Units is { Count: > 1 };

    public bool IsBaseUnit => UnitFactor == 1;

    /// <summary>The unit stock is counted in.</summary>
    public string BaseUnitName => Units is { Count: > 0 } units ? units[0].Name : Unit;

    public decimal ToBaseQuantity(decimal quantity) => ProductUnit.ToBaseQuantity(quantity, UnitFactor);

    /// <summary>
    /// The same product sold in <paramref name="name"/> (null = base unit); null when it no longer has that unit, or
    /// when <paramref name="factor"/> is given and the unit now holds a different number.
    /// </summary>
    public PosProductDto? InUnit(string? name, int? factor = null)
    {
        if (Units is not { Count: > 0 } units)
        {
            return factor is null or 1 ? this : null;
        }

        var unit = name is null ? units[0] : units.FirstOrDefault(u => ProductUnit.SameName(u.Name, name));
        return unit is null || (factor is { } f && f != unit.Factor)
            ? null
            : this with { Unit = unit.Name, UnitFactor = unit.Factor, Barcode = unit.Barcode, SellPrice = unit.SellPrice };
    }

    /// <summary>The same unit on a freshly read product – its base unit stays the base unit even when renamed meanwhile.</summary>
    public PosProductDto? SameUnitOf(PosProductDto fresh)
    {
        ArgumentNullException.ThrowIfNull(fresh);
        return IsBaseUnit ? fresh.InUnit(null) : fresh.InUnit(Unit, UnitFactor);
    }

    /// <summary>The next larger unit, wrapping round to the base unit; this product itself when it has only one.</summary>
    public PosProductDto NextUnit() =>
        HasUnits ? InUnit((Units!.FirstOrDefault(u => u.Factor > UnitFactor) ?? Units![0]).Name)! : this;
}

/// <summary>A unit the product can be sold in; the base unit has factor 1.</summary>
public sealed record PosUnit(string Name, int Factor, string? Barcode, decimal SellPrice);

/// <summary>Units of a product, base unit first; compares by content so <see cref="PosProductDto"/> keeps value equality.</summary>
public sealed class PosUnitList(IEnumerable<PosUnit> units) : IReadOnlyList<PosUnit>, IEquatable<PosUnitList>
{
    private readonly PosUnit[] _units = units.OrderBy(u => u.Factor).ToArray();

    public PosUnit this[int index] => _units[index];

    public int Count => _units.Length;

    public bool Equals(PosUnitList? other) => other is not null && _units.SequenceEqual(other._units);

    public override bool Equals(object? obj) => Equals(obj as PosUnitList);

    public override int GetHashCode() => _units.Aggregate(0, HashCode.Combine);

    public IEnumerator<PosUnit> GetEnumerator() => ((IEnumerable<PosUnit>)_units).GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
