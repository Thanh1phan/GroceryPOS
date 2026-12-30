using GroceryPOS.Application.Abstractions;
using GroceryPOS.Domain.Inventory;

namespace GroceryPOS.Application.Inventory;

/// <summary>
/// The open lots of the products one use case touches, loaded once and kept in step with the movements it writes
/// (<see cref="StockLots"/> does the arithmetic). Without a lot repository (lot tracking not wired) every call is a no-op.
/// </summary>
internal sealed class LotBook
{
    private readonly IStockLotRepository? _repository;
    private readonly Dictionary<int, List<StockLot>> _open;

    private LotBook(IStockLotRepository? repository, Dictionary<int, List<StockLot>> open)
    {
        _repository = repository;
        _open = open;
    }

    public static async Task<LotBook> LoadAsync(
        IStockLotRepository? repository, IEnumerable<int> productIds, CancellationToken cancellationToken)
    {
        var ids = productIds.Distinct().ToList();
        if (repository is null || ids.Count == 0)
        {
            return new LotBook(repository, new Dictionary<int, List<StockLot>>());
        }

        var lots = await repository.ListOpenByProductsAsync(ids, cancellationToken);
        return new LotBook(repository, lots.GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.ToList()));
    }

    /// <summary>Stock going out: preferred lots, untracked stock, then FEFO.</summary>
    public void Consume(StockMovement movement, IEnumerable<StockLot>? preferred = null)
    {
        if (_repository is not null)
        {
            StockLots.Consume(movement, LotsOf(movement.ProductId), preferred);
        }
    }

    /// <summary>A received line with a lot number or expiry date opens a lot; otherwise the stock is untracked.</summary>
    public StockLot? Receive(StockMovement movement, string? lotNumber, DateOnly? expiryDate)
    {
        if (_repository is null || (string.IsNullOrWhiteSpace(lotNumber) && expiryDate is null))
        {
            return null;
        }

        var lot = StockLots.Receive(movement, lotNumber, expiryDate, LotsOf(movement.ProductId));
        _repository.Add(lot);
        LotsOf(movement.ProductId).Add(lot);
        return lot;
    }

    /// <summary>Goods coming back go into the lots they left (at most <paramref name="sources"/> per lot).</summary>
    public void Restore(StockMovement movement, IEnumerable<LotAllocation> sources)
    {
        if (_repository is null)
        {
            return;
        }

        var list = sources.Where(s => s.Lot.ProductId == movement.ProductId).Select(s => (s.Lot, s.Quantity)).ToList();
        StockLots.Restore(movement, list, LotsOf(movement.ProductId));
        foreach (var (lot, _) in list)
        {
            if (!LotsOf(movement.ProductId).Contains(lot))
            {
                LotsOf(movement.ProductId).Add(lot);
            }
        }
    }

    /// <summary>
    /// What may still go back into each lot for an invoice: taken by its sale minus already given back by its returns.
    /// </summary>
    public static async Task<IReadOnlyList<LotAllocation>> ReturnableAsync(
        IStockLotRepository? repository,
        string saleCode,
        IReadOnlyCollection<string> earlierReturnCodes,
        CancellationToken cancellationToken)
    {
        if (repository is null)
        {
            return [];
        }

        var taken = await repository.ListAllocationsAsync([saleCode], StockMovementType.Sale, cancellationToken);
        var given = earlierReturnCodes.Count == 0
            ? []
            : await repository.ListAllocationsAsync(earlierReturnCodes, StockMovementType.CustomerReturn, cancellationToken);
        return taken.Concat(given)
            .GroupBy(a => a.Lot)
            .Select(g => new LotAllocation(g.Key, -g.Sum(a => a.Quantity)))
            .Where(a => a.Quantity > 0)
            .ToList();
    }

    private List<StockLot> LotsOf(int productId)
    {
        if (!_open.TryGetValue(productId, out var lots))
        {
            lots = new List<StockLot>();
            _open[productId] = lots;
        }

        return lots;
    }
}
