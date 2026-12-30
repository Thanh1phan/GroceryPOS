using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Common;

namespace GroceryPOS.Domain.Inventory;

/// <summary>
/// A batch of one product received together (lô hàng): the lot number and expiry date written on the goods receipt
/// line, and how much of it is still in stock (<see cref="Quantity"/>, base units). Lots exist only for stock received
/// with a lot number or an expiry date; the rest of a product's stock is "không theo lô" (untracked).
/// <para>
/// Invariant kept by <see cref="StockLots"/>: the lots of a product never hold more than its stock
/// (Σ <see cref="Quantity"/> ≤ max(stock, 0)), so "lot stock + untracked stock = product stock" always reconciles.
/// </para>
/// </summary>
public sealed class StockLot : Entity
{
    public const int LotNumberLength = 32;

    /// <summary>Earliest and latest expiry dates accepted – anything outside is a typing mistake (e.g. 2205).</summary>
    public static readonly DateOnly MinExpiry = new(2000, 1, 1);

    public static readonly DateOnly MaxExpiry = new(2099, 12, 31);

    private StockLot()
    {
    }

    internal StockLot(int productId, string? lotNumber, DateOnly? expiryDate, DateTimeOffset receivedAt, string? referenceCode, decimal receivedQuantity)
    {
        ProductId = productId;
        LotNumber = NormalizeLotNumber(lotNumber);
        ExpiryDate = ValidateExpiry(expiryDate);
        if (LotNumber is null && ExpiryDate is null)
        {
            throw new DomainException("lot.empty", "Lô hàng cần có số lô hoặc hạn sử dụng.");
        }

        ReceivedAt = receivedAt;
        ReferenceCode = Guard.Optional(referenceCode, 32);
        ReceivedQuantity = receivedQuantity;
    }

    public int ProductId { get; private set; }
    public Product? Product { get; private set; }

    /// <summary>Supplier's lot / batch number (số lô); null when only the expiry date was written.</summary>
    public string? LotNumber { get; private set; }

    /// <summary>Hạn sử dụng (last day the goods may be sold); null for a lot without an expiry date.</summary>
    public DateOnly? ExpiryDate { get; private set; }

    public DateTimeOffset ReceivedAt { get; private set; }

    /// <summary>Goods receipt that brought the lot in (PN...).</summary>
    public string? ReferenceCode { get; private set; }

    /// <summary>Base units received.</summary>
    public decimal ReceivedQuantity { get; private set; }

    /// <summary>Base units of this lot still in stock.</summary>
    public decimal Quantity { get; private set; }

    public bool IsOpen => Quantity > 0;

    /// <summary>Past its expiry date on <paramref name="today"/> (the expiry day itself is still sellable).</summary>
    public bool IsExpiredOn(DateOnly today) => ExpiryDate is { } expiry && expiry < today;

    /// <summary>Days from <paramref name="today"/> to the expiry date (0 = expires today, negative = expired); null without one.</summary>
    public int? DaysToExpiry(DateOnly today) => ExpiryDate is { } expiry ? expiry.DayNumber - today.DayNumber : null;

    /// <summary>"Lô A123 · HSD 15/01/2027" for ledgers and messages.</summary>
    public string Display =>
        string.Join(" · ", new[]
        {
            LotNumber is null ? null : $"Lô {LotNumber}",
            ExpiryDate is { } e ? $"HSD {e:dd/MM/yyyy}" : null,
        }.Where(s => s is not null));

    /// <summary>Trims a typed lot number; null when blank. Longer than <see cref="LotNumberLength"/> is refused.</summary>
    public static string? NormalizeLotNumber(string? lotNumber)
    {
        var trimmed = lotNumber?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        if (trimmed.Length > LotNumberLength)
        {
            throw new DomainException("lot.number", $"Số lô tối đa {LotNumberLength} ký tự.");
        }

        return trimmed.ToUpperInvariant();
    }

    public static DateOnly? ValidateExpiry(DateOnly? expiryDate)
    {
        if (expiryDate is { } e && (e < MinExpiry || e > MaxExpiry))
        {
            throw new DomainException("lot.expiry", $"Hạn sử dụng {e:dd/MM/yyyy} không hợp lệ.");
        }

        return expiryDate;
    }

    internal void Take(decimal quantity)
    {
        if (quantity <= 0 || quantity > Quantity)
        {
            throw new InvalidOperationException($"Cannot take {quantity} from lot {Id} holding {Quantity}.");
        }

        Quantity -= quantity;
    }

    internal void Put(decimal quantity)
    {
        if (quantity <= 0)
        {
            throw new InvalidOperationException($"Cannot put {quantity} into lot {Id}.");
        }

        Quantity += quantity;
    }
}

/// <summary>How much of one <see cref="StockMovement"/> went into (+) or came out of (−) one <see cref="StockLot"/>.</summary>
public sealed class StockMovementLot : Entity
{
    private StockMovementLot()
    {
    }

    internal StockMovementLot(StockLot lot, decimal quantity)
    {
        Lot = lot;
        StockLotId = lot.Id;
        Quantity = quantity;
    }

    public int StockMovementId { get; private set; }
    public int StockLotId { get; private set; }
    public StockLot? Lot { get; private set; }

    /// <summary>Signed base units: positive = into the lot, negative = out of it.</summary>
    public decimal Quantity { get; private set; }
}
