using GroceryPOS.Domain.Inventory;

namespace GroceryPOS.Application.Inventory;

/// <summary>Manual adjustment of one product. <see cref="Quantity"/> is signed (+ in, − out).</summary>
public sealed record StockAdjustmentRequest(int ProductId, decimal Quantity, StockAdjustmentReason Reason, string? Note = null);

public sealed record StockAdjustmentResult(
    int ProductId,
    string ProductCode,
    string ProductName,
    decimal Quantity,
    decimal BalanceAfter,
    decimal CostValue,
    bool IsLowStock);

public sealed record StockCountLine(int ProductId, decimal CountedQuantity);

/// <summary>Physical stock count (kiểm kê) for several products at once.</summary>
public sealed record StockCountRequest(IReadOnlyList<StockCountLine> Lines, string? Note = null);

public sealed record StockCountLineResult(
    int ProductId,
    string ProductCode,
    string ProductName,
    string Unit,
    decimal RecordedQuantity,
    decimal CountedQuantity,
    decimal UnitCost)
{
    /// <summary>Counted minus recorded: negative = shortage, positive = surplus.</summary>
    public decimal Variance => CountedQuantity - RecordedQuantity;

    public decimal VarianceValue => Math.Round(Variance * UnitCost, 0, MidpointRounding.AwayFromZero);
}

public sealed record StockCountResult(string Code, DateTimeOffset CountedAt, IReadOnlyList<StockCountLineResult> Lines)
{
    public int MismatchCount => Lines.Count(l => l.Variance != 0);

    public decimal ShortageValue => Lines.Where(l => l.Variance < 0).Sum(l => l.VarianceValue);

    public decimal SurplusValue => Lines.Where(l => l.Variance > 0).Sum(l => l.VarianceValue);

    public decimal NetVarianceValue => Lines.Sum(l => l.VarianceValue);
}

/// <summary>One row of a product's stock card (thẻ kho).</summary>
public sealed record StockLedgerEntry(
    int Id,
    DateTimeOffset Timestamp,
    StockMovementType Type,
    string TypeName,
    string? ReferenceCode,
    decimal QuantityIn,
    decimal QuantityOut,
    decimal BalanceAfter,
    decimal UnitCost,
    string? ReasonName,
    string? Note);

public sealed record StockLedger(
    int ProductId,
    string ProductCode,
    string ProductName,
    string Unit,
    decimal OpeningBalance,
    decimal TotalIn,
    decimal TotalOut,
    decimal ClosingBalance,
    IReadOnlyList<StockLedgerEntry> Entries);

public sealed record LowStockItem(
    int ProductId,
    string ProductCode,
    string ProductName,
    string Unit,
    decimal StockQuantity,
    decimal MinStockLevel,
    decimal CostPrice)
{
    public bool IsOutOfStock => StockQuantity <= 0;

    /// <summary>Quantity needed to get back to the minimum level.</summary>
    public decimal Shortage => Math.Max(0, MinStockLevel - StockQuantity);
}

/// <summary>One product on the stock list (danh sách tồn kho) with its stock value at cost.</summary>
public sealed record StockItem(
    int ProductId,
    string ProductCode,
    string? Barcode,
    string ProductName,
    int CategoryId,
    string CategoryName,
    string Unit,
    decimal StockQuantity,
    decimal MinStockLevel,
    decimal CostPrice,
    decimal SellPrice,
    bool IsActive,
    StockPackList? Packs = null)
{
    /// <summary>Conversion units (thùng, lốc…) the product is also bought and sold in; empty when none.</summary>
    public IReadOnlyList<StockPack> PackUnits => Packs ?? StockPackList.Empty;

    /// <summary>The conversion unit called <paramref name="name"/> (case ignored), or null.</summary>
    public StockPack? FindPack(string? name) =>
        PackUnits.FirstOrDefault(p => Domain.Catalog.ProductUnit.SameName(p.Name, name));

    public bool IsOutOfStock => StockQuantity <= 0;

    public bool IsLowStock => StockQuantity <= MinStockLevel;

    /// <summary>Stock value at cost (giá trị tồn); negative stock counts as zero.</summary>
    public decimal StockValue => Math.Round(Math.Max(0, StockQuantity) * CostPrice, 0, MidpointRounding.AwayFromZero);

    public string StatusName => !IsActive ? "Ngừng kinh doanh"
        : StockQuantity < 0 ? "Tồn âm"
        : IsOutOfStock ? "Hết hàng"
        : IsLowStock ? "Sắp hết"
        : "Còn hàng";
}

/// <summary>A conversion unit of a stocked product: <see cref="Factor"/> base units, with its own barcode.</summary>
public sealed record StockPack(string Name, int Factor, string? Barcode);

/// <summary>Packs of a product, smallest first; compares by content so <see cref="StockItem"/> keeps value equality.</summary>
public sealed class StockPackList(IEnumerable<StockPack> packs) : IReadOnlyList<StockPack>, IEquatable<StockPackList>
{
    public static readonly StockPackList Empty = new([]);

    private readonly StockPack[] _packs = packs.OrderBy(p => p.Factor).ToArray();

    public StockPack this[int index] => _packs[index];

    public int Count => _packs.Length;

    public bool Equals(StockPackList? other) => other is not null && _packs.SequenceEqual(other._packs);

    public override bool Equals(object? obj) => Equals(obj as StockPackList);

    public override int GetHashCode() => _packs.Aggregate(0, HashCode.Combine);

    public IEnumerator<StockPack> GetEnumerator() => ((IEnumerable<StockPack>)_packs).GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>One lot still in stock (lô hàng): what is left of it and how far it is from its expiry date.</summary>
public sealed record StockLotDto(
    int LotId,
    string? LotNumber,
    DateOnly? ExpiryDate,
    DateTimeOffset ReceivedAt,
    string? ReferenceCode,
    decimal ReceivedQuantity,
    decimal Quantity,
    int? DaysToExpiry)
{
    public bool IsExpired => DaysToExpiry < 0;
}

/// <summary>
/// A product's stock split by lot, FEFO order, plus the stock in no lot (<see cref="UntrackedQuantity"/>, received
/// without a lot number / expiry date or before lots were recorded): Σ lots + untracked = stock (when stock ≥ 0).
/// </summary>
public sealed record ProductLots(
    int ProductId,
    string ProductCode,
    string ProductName,
    string Unit,
    decimal StockQuantity,
    decimal UntrackedQuantity,
    IReadOnlyList<StockLotDto> Lots)
{
    public decimal LotQuantity => Lots.Sum(l => l.Quantity);
}
