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

/// <summary>
/// One open lot on the "Sắp hết hạn" list: past its date (<see cref="IsExpired"/>), expiring today, or within the
/// warning window. <see cref="CostValue"/> is the lot's remaining quantity at the product's current cost.
/// </summary>
public sealed record ExpiringLotItem(
    int LotId,
    int ProductId,
    string ProductCode,
    string ProductName,
    string Unit,
    bool ProductActive,
    string? LotNumber,
    DateOnly ExpiryDate,
    int DaysToExpiry,
    decimal Quantity,
    decimal CostPrice,
    string? ReferenceCode,
    DateTimeOffset ReceivedAt)
{
    public const string ExpiredStatus = "Đã hết hạn";
    public const string ExpiresTodayStatus = "Hết hạn hôm nay";
    public const string ExpiringStatus = "Sắp hết hạn";

    public bool IsExpired => DaysToExpiry < 0;

    /// <summary>The expiry date as a DateTime (midnight) for grids that format and sort dates.</summary>
    public DateTime ExpiryDateTime => ExpiryDate.ToDateTime(TimeOnly.MinValue);

    /// <summary>Expired or expiring today: may be written off as "Hết hạn".</summary>
    public bool CanWriteOff => DaysToExpiry <= 0;

    public decimal CostValue => Math.Round(Quantity * CostPrice, 0, MidpointRounding.AwayFromZero);

    /// <summary>"Lô A123 · HSD 15/01/2027" (or just the date when the lot has no number).</summary>
    public string LotDisplay => LotText(LotNumber, ExpiryDate);

    /// <summary>"Quá hạn 3 ngày", "Hôm nay", "Còn 12 ngày".</summary>
    public string DaysText => DaysToExpiry switch
    {
        < 0 => $"Quá hạn {-DaysToExpiry} ngày",
        0 => "Hôm nay",
        _ => $"Còn {DaysToExpiry} ngày",
    };

    public string StatusName => DaysToExpiry switch
    {
        < 0 => ExpiredStatus,
        0 => ExpiresTodayStatus,
        _ => ExpiringStatus,
    };

    public static string LotText(string? lotNumber, DateOnly? expiry) =>
        string.Join(" · ", new[]
        {
            lotNumber is null ? null : $"Lô {lotNumber}",
            expiry is { } e ? $"HSD {e:dd/MM/yyyy}" : null,
        }.Where(s => s is not null));
}

/// <summary>
/// Lots past their date or expiring within <see cref="WarningDays"/> days of <see cref="Today"/> (store calendar),
/// earliest expiry first.
/// </summary>
public sealed record ExpiryOverview(DateOnly Today, int WarningDays, IReadOnlyList<ExpiringLotItem> Lots)
{
    public static readonly ExpiryOverview Empty = new(DateOnly.MinValue, 0, []);

    public IReadOnlyList<ExpiringLotItem> Expired => Lots.Where(l => l.IsExpired).ToList();

    public int ExpiredCount => Lots.Count(l => l.IsExpired);

    /// <summary>Lots not yet expired (today included) inside the warning window.</summary>
    public int ExpiringCount => Lots.Count(l => !l.IsExpired);

    public decimal ExpiredValue => Lots.Where(l => l.IsExpired).Sum(l => l.CostValue);

    public decimal ExpiringValue => Lots.Where(l => !l.IsExpired).Sum(l => l.CostValue);
}

/// <summary>One lot to write off and the base units of it found expired on the shelf.</summary>
public sealed record LotWriteOffLine(int LotId, decimal Quantity);

/// <summary>Hủy hàng hết hạn: takes the quantities out of exactly these lots (reason "Hết hạn").</summary>
public sealed record LotWriteOffRequest(IReadOnlyList<LotWriteOffLine> Lines, string? Note = null);

public sealed record LotWriteOffLineResult(
    int LotId,
    int ProductId,
    string ProductCode,
    string ProductName,
    string Unit,
    string LotDisplay,
    decimal Quantity,
    decimal BalanceAfter,
    decimal CostValue,
    decimal LotQuantityLeft);

public sealed record LotWriteOffResult(IReadOnlyList<LotWriteOffLineResult> Lines)
{
    /// <summary>Cost of the goods written off (positive VND).</summary>
    public decimal TotalValue => -Lines.Sum(l => l.CostValue);
}

/// <summary>One step of the order stock leaves a product in: untracked stock (<see cref="Lot"/> null) or a lot.</summary>
public sealed record FefoTake(StockLotDto? Lot, decimal Quantity);

/// <summary>
/// Preview of where an outgoing quantity will be taken from – the same order as <c>StockLots.Consume</c>: untracked
/// stock first (it is the oldest), then lots by earliest expiry, lots without a date last.
/// </summary>
public static class FefoPlan
{
    /// <summary>The takes for <paramref name="quantity"/>; less than asked when the product holds less.</summary>
    public static IReadOnlyList<FefoTake> For(ProductLots lots, decimal quantity)
    {
        ArgumentNullException.ThrowIfNull(lots);
        var takes = new List<FefoTake>();
        var need = quantity;
        if (need <= 0)
        {
            return takes;
        }

        var untracked = Math.Min(need, lots.UntrackedQuantity);
        if (untracked > 0)
        {
            takes.Add(new FefoTake(null, untracked));
            need -= untracked;
        }

        foreach (var lot in lots.Lots
                     .OrderBy(l => l.ExpiryDate ?? DateOnly.MaxValue).ThenBy(l => l.ReceivedAt).ThenBy(l => l.LotId))
        {
            if (need <= 0)
            {
                break;
            }

            var take = Math.Min(need, lot.Quantity);
            if (take > 0)
            {
                takes.Add(new FefoTake(lot, take));
                need -= take;
            }
        }

        return takes;
    }

    /// <summary>"2 hộp chưa theo lô, 3 hộp Lô L2 · HSD 15/01/2027" – null when nothing would come from a lot.</summary>
    public static string? Describe(IReadOnlyList<FefoTake> takes, string unit)
    {
        ArgumentNullException.ThrowIfNull(takes);
        if (takes.All(t => t.Lot is null))
        {
            return null;
        }

        return string.Join(", ", takes.Select(t =>
            $"{t.Quantity.ToString("0.###", Formatting.Vnd.Culture)} {unit} "
            + (t.Lot is { } lot ? ExpiringLotItem.LotText(lot.LotNumber, lot.ExpiryDate) + (lot.IsExpired ? " (đã hết hạn)" : string.Empty) : "chưa theo lô")));
    }
}
