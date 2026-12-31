using GroceryPOS.Application.Common;
using GroceryPOS.Application.Inventory;

namespace GroceryPOS.Presentation.Tests;

internal sealed class FakeInventoryService : IInventoryService
{
    public List<StockItem> Stock { get; } = new();
    public List<LowStockItem> Low { get; } = new();
    public Error? FailStockWith { get; set; }
    public Error? FailLowWith { get; set; }
    public Error? FailAdjustWith { get; set; }
    public List<string> Calls { get; } = new();
    public StockAdjustmentRequest? LastAdjustment { get; private set; }

    /// <summary>Awaited inside <see cref="GetStockListAsync"/> when set (to overlap two loads).</summary>
    public Func<Task>? BeforeStockReturns { get; set; }

    public Task<Result<StockAdjustmentResult>> AdjustAsync(StockAdjustmentRequest request, CancellationToken cancellationToken = default)
    {
        Calls.Add($"adjust:{request.ProductId}:{request.Quantity}:{request.Reason}");
        LastAdjustment = request;
        if (FailAdjustWith is { } e)
        {
            return Task.FromResult(Result.Failure<StockAdjustmentResult>(e));
        }

        var product = Stock.Single(s => s.ProductId == request.ProductId);
        var after = product.StockQuantity + request.Quantity;
        return Task.FromResult(Result.Success(new StockAdjustmentResult(
            product.ProductId, product.ProductCode, product.ProductName, request.Quantity, after,
            Math.Round(request.Quantity * product.CostPrice, 0), after <= product.MinStockLevel)));
    }

    public Error? FailCountWith { get; set; }
    public StockCountRequest? LastCount { get; private set; }

    public Task<Result<StockCountResult>> CountAsync(StockCountRequest request, CancellationToken cancellationToken = default)
    {
        Calls.Add($"count:{request.Lines.Count}");
        LastCount = request;
        if (FailCountWith is { } e)
        {
            return Task.FromResult(Result.Failure<StockCountResult>(e));
        }

        var lines = request.Lines.Select(l =>
        {
            var p = Stock.Single(s => s.ProductId == l.ProductId);
            return new StockCountLineResult(p.ProductId, p.ProductCode, p.ProductName, p.Unit, p.StockQuantity, l.CountedQuantity, p.CostPrice);
        }).ToList();
        return Task.FromResult(Result.Success(new StockCountResult("KK261211-0001", DateTimeOffset.UnixEpoch, lines)));
    }

    public Task<Result<StockLedger>> GetLedgerAsync(int productId, DateTimeOffset? from = null, DateTimeOffset? to = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The stock card form loads its own data.");

    public Dictionary<int, ProductLots> Lots { get; } = new();
    public Error? FailLotsWith { get; set; }

    public Task<Result<ProductLots>> GetLotsAsync(int productId, CancellationToken cancellationToken = default)
    {
        Calls.Add($"lots:{productId}");
        if (FailLotsWith is { } e)
        {
            return Task.FromResult(Result.Failure<ProductLots>(e));
        }

        return Task.FromResult(Lots.TryGetValue(productId, out var lots)
            ? Result.Success(lots)
            : Result.Failure<ProductLots>(InventoryErrors.ProductNotFound(productId)));
    }

    public ExpiryOverview Expiry { get; set; } = new(new DateOnly(2026, 12, 31), 30, []);
    public Error? FailExpiryWith { get; set; }
    public Error? FailWriteOffWith { get; set; }
    public List<LotWriteOffRequest> WriteOffs { get; } = new();

    public Task<Result<ExpiryOverview>> GetExpiringAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("expiry");
        return Task.FromResult(FailExpiryWith is { } e ? Result.Failure<ExpiryOverview>(e) : Result.Success(Expiry));
    }

    public Task<Result<LotWriteOffResult>> WriteOffLotsAsync(LotWriteOffRequest request, CancellationToken cancellationToken = default)
    {
        Calls.Add($"writeoff:{string.Join(",", request.Lines.Select(l => $"{l.LotId}x{l.Quantity}"))}");
        WriteOffs.Add(request);
        if (FailWriteOffWith is { } e)
        {
            return Task.FromResult(Result.Failure<LotWriteOffResult>(e));
        }

        var lines = request.Lines.Select(l =>
        {
            var lot = Expiry.Lots.Single(x => x.LotId == l.LotId);
            return new LotWriteOffLineResult(
                lot.LotId, lot.ProductId, lot.ProductCode, lot.ProductName, lot.Unit, lot.LotDisplay,
                l.Quantity, 0, -Math.Round(l.Quantity * lot.CostPrice, 0), lot.Quantity - l.Quantity);
        }).ToList();
        return Task.FromResult(Result.Success(new LotWriteOffResult(lines)));
    }

    public async Task<Result<IReadOnlyList<StockItem>>> GetStockListAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("stock");
        var snapshot = Stock.ToList();
        if (BeforeStockReturns is { } wait)
        {
            await wait();
        }

        return FailStockWith is { } e ? Result.Failure<IReadOnlyList<StockItem>>(e) : Result.Success<IReadOnlyList<StockItem>>(snapshot);
    }

    public Task<Result<IReadOnlyList<LowStockItem>>> GetLowStockAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("low");
        return Task.FromResult(FailLowWith is { } e ? Result.Failure<IReadOnlyList<LowStockItem>>(e) : Result.Success<IReadOnlyList<LowStockItem>>(Low.ToList()));
    }
}
