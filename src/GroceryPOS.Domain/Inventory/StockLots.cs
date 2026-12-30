namespace GroceryPOS.Domain.Inventory;

/// <summary>
/// Keeps a product's lots (<see cref="StockLot"/>) in step with its stock ledger. Call exactly one of these right after
/// <see cref="StockMovement.Apply"/> for a product that may have lots; each records on the movement which lots it touched.
/// <list type="bullet">
/// <item><see cref="Receive"/> – a goods receipt line with a lot number / expiry date opens a new lot.</item>
/// <item><see cref="Consume"/> – stock going out (sale, supplier return, write-off, count shortfall). Order: the
/// <c>preferred</c> lots (a supplier return of a given receipt), then the untracked stock – stock that has no lot is
/// stock received before lots were recorded, or without a date, and is treated as the oldest – then FEFO: earliest
/// expiry first, lots without an expiry last, older receipts first.</item>
/// <item><see cref="Restore"/> – goods coming back (void, customer return) go back into the lots they left, earliest
/// expiry first, never more than they took.</item>
/// </list>
/// Stock coming in any other way (positive adjustment, count surplus) is untracked. Every operation ends with the
/// invariant Σ open lots ≤ max(stock, 0): a product oversold into negative stock has its lots emptied first.
/// </summary>
public static class StockLots
{
    /// <summary>Lots are compared by reference: a lot opened in this unit of work has no id yet.</summary>
    private static readonly IEqualityComparer<StockLot> SameLot = ReferenceEqualityComparer.Instance;

    /// <summary>First-expired-first-out order: earliest expiry, lots without one last, then oldest receipt.</summary>
    public static IOrderedEnumerable<StockLot> FefoOrder(IEnumerable<StockLot> lots) =>
        lots.OrderBy(l => l.ExpiryDate ?? DateOnly.MaxValue).ThenBy(l => l.ReceivedAt).ThenBy(l => l.Id);

    /// <summary>Stock of a product that is in no lot: max(stock, 0) − Σ open lots (never below 0).</summary>
    public static decimal UntrackedQuantity(decimal stockQuantity, IEnumerable<StockLot> productLots) =>
        Math.Max(0, Math.Max(stockQuantity, 0) - productLots.Where(l => l.IsOpen).Sum(l => l.Quantity));

    /// <summary>Opens a lot for a goods receipt line and puts the received quantity into it.</summary>
    /// <param name="productLots">The product's open lots (to keep Σ lots ≤ stock when stock was negative).</param>
    public static StockLot Receive(StockMovement movement, string? lotNumber, DateOnly? expiryDate, IEnumerable<StockLot> productLots)
    {
        ArgumentNullException.ThrowIfNull(movement);
        EnsureDirection(movement, inbound: true);
        var lot = new StockLot(movement.ProductId, lotNumber, expiryDate, movement.Timestamp, movement.ReferenceCode, movement.Quantity);
        var others = Open(productLots, movement.ProductId);

        // Units sold into negative stock before this delivery came out of it.
        var room = Math.Max(movement.BalanceAfter, 0) - others.Sum(l => l.Quantity);
        var put = Math.Min(movement.Quantity, Math.Max(room, 0));
        if (put > 0)
        {
            lot.Put(put);
            movement.AddLot(lot, put);
        }

        others.Add(lot);
        Reconcile(movement, others);
        return lot;
    }

    /// <summary>Takes an outgoing movement out of the lots (see the class summary for the order).</summary>
    /// <param name="productLots">The product's open lots.</param>
    /// <param name="preferred">Lots to take from first, e.g. the lots of the receipt being returned to the supplier.</param>
    public static void Consume(StockMovement movement, IEnumerable<StockLot> productLots, IEnumerable<StockLot>? preferred = null)
    {
        ArgumentNullException.ThrowIfNull(movement);
        EnsureDirection(movement, inbound: false);
        var first = preferred is null ? new List<StockLot>() : Open(preferred, movement.ProductId);
        var lots = Union(Open(productLots, movement.ProductId), first);
        var need = -movement.Quantity;
        var untracked = Math.Max(0, Math.Max(movement.BalanceBefore, 0) - lots.Sum(l => l.Quantity));

        foreach (var lot in FefoOrder(first))
        {
            need -= Take(movement, lot, need);
        }

        need -= Math.Min(need, untracked);
        foreach (var lot in FefoOrder(lots))
        {
            need -= Take(movement, lot, need);
        }

        Reconcile(movement, lots);
    }

    /// <summary>
    /// Puts returning goods back into the lots they came from. <paramref name="sources"/> are lots with the most each
    /// may get back (what the original sale took minus what earlier returns already gave back); whatever does not fit
    /// stays untracked.
    /// </summary>
    public static void Restore(StockMovement movement, IEnumerable<(StockLot Lot, decimal Quantity)> sources, IEnumerable<StockLot> productLots)
    {
        ArgumentNullException.ThrowIfNull(movement);
        ArgumentNullException.ThrowIfNull(sources);
        EnsureDirection(movement, inbound: true);
        var bySource = sources
            .Where(s => s.Lot.ProductId == movement.ProductId && s.Quantity > 0)
            .GroupBy(s => s.Lot, SameLot)
            .ToDictionary(g => g.Key, g => g.Sum(s => s.Quantity), SameLot);
        var lots = Union(Open(productLots, movement.ProductId), bySource.Keys);
        var left = Math.Min(movement.Quantity, Math.Max(0, Math.Max(movement.BalanceAfter, 0) - lots.Where(l => l.IsOpen).Sum(l => l.Quantity)));
        foreach (var lot in FefoOrder(bySource.Keys))
        {
            if (left <= 0)
            {
                break;
            }

            var put = Math.Min(left, bySource[lot]);
            lot.Put(put);
            movement.AddLot(lot, put);
            left -= put;
        }

        Reconcile(movement, lots);
    }

    private static decimal Take(StockMovement movement, StockLot lot, decimal need)
    {
        var take = Math.Min(need, lot.Quantity);
        if (take <= 0)
        {
            return 0;
        }

        lot.Take(take);
        movement.AddLot(lot, -take);
        return take;
    }

    /// <summary>Restores Σ open lots ≤ max(stock, 0) by emptying lots FEFO (a ledger that drifted heals here).</summary>
    private static void Reconcile(StockMovement movement, List<StockLot> lots)
    {
        var excess = lots.Where(l => l.IsOpen).Sum(l => l.Quantity) - Math.Max(movement.BalanceAfter, 0);
        foreach (var lot in FefoOrder(lots.Where(l => l.IsOpen).ToList()))
        {
            if (excess <= 0)
            {
                break;
            }

            excess -= Take(movement, lot, excess);
        }
    }

    private static List<StockLot> Open(IEnumerable<StockLot> lots, int productId)
    {
        ArgumentNullException.ThrowIfNull(lots);
        return lots.Where(l => l.ProductId == productId && l.IsOpen).Distinct(SameLot).ToList();
    }

    private static List<StockLot> Union(IEnumerable<StockLot> a, IEnumerable<StockLot> b) =>
        a.Concat(b).Distinct(SameLot).ToList();

    private static void EnsureDirection(StockMovement movement, bool inbound)
    {
        if (movement.IsInbound != inbound)
        {
            throw new InvalidOperationException(inbound ? "Lots are filled by inbound movements only." : "Lots are consumed by outbound movements only.");
        }
    }
}
