using GroceryPOS.Domain.Inventory;

namespace GroceryPOS.Application.Abstractions;

public interface IStockMovementRepository : IRepository<StockMovement>
{
    /// <summary>
    /// Movements of one product ordered by time (then id), optionally limited to
    /// <paramref name="from"/> (inclusive) .. <paramref name="to"/> (exclusive).
    /// </summary>
    Task<IReadOnlyList<StockMovement>> ListByProductAsync(
        int productId,
        DateTimeOffset? from = null,
        DateTimeOffset? to = null,
        CancellationToken cancellationToken = default);
}

/// <summary>A movement's share in one lot (signed base units), as recorded in <see cref="StockMovement.Lots"/>.</summary>
public sealed record LotAllocation(StockLot Lot, decimal Quantity);

public interface IStockLotRepository : IRepository<StockLot>
{
    /// <summary>Lots of these products that still hold stock (tracked, so the caller can change them).</summary>
    Task<IReadOnlyList<StockLot>> ListOpenByProductsAsync(IReadOnlyCollection<int> productIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lots still holding stock whose expiry date is on or before <paramref name="until"/> (expired ones included),
    /// with their product loaded – the "sắp hết hạn" list. Not tracked.
    /// </summary>
    Task<IReadOnlyList<StockLot>> ListExpiringAsync(DateOnly until, CancellationToken cancellationToken = default);

    /// <summary>Lots opened by one document (a goods receipt code), open or not.</summary>
    Task<IReadOnlyList<StockLot>> ListByReferenceAsync(string referenceCode, CancellationToken cancellationToken = default);

    /// <summary>
    /// What the movements of <paramref name="type"/> written by these documents did to each lot (one entry per
    /// movement and lot, lots tracked) – e.g. which lots an invoice's sale took from.
    /// </summary>
    Task<IReadOnlyList<LotAllocation>> ListAllocationsAsync(
        IReadOnlyCollection<string> referenceCodes, StockMovementType type, CancellationToken cancellationToken = default);
}
