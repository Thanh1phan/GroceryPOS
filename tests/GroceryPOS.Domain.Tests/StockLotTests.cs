using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Inventory;
using GroceryPOS.Domain.Purchasing;

namespace GroceryPOS.Domain.Tests;

public sealed class StockLotTests
{
    private static readonly DateOnly Today = new(2026, 12, 30);
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 9, 0, 0, TimeSpan.FromHours(7));

    private readonly Product _milk = new Product("SUA01", "Sữa tươi", 1, "hộp", 7_000, 9_000).WithId(1);
    private readonly List<StockLot> _lots = new();
    private int _nextLotId = 1;

    private StockMovement Move(StockMovementType type, decimal quantity, string? reference = null) =>
        StockMovement.Apply(_milk, type, quantity, Now, 1, reference, reason: type == StockMovementType.Adjustment ? (quantity < 0 ? StockAdjustmentReason.Expired : StockAdjustmentReason.Found) : null, allowNegative: true);

    private StockLot Receive(decimal quantity, string? lot, int days, DateTimeOffset? at = null)
    {
        var movement = StockMovement.Apply(_milk, StockMovementType.GoodsReceipt, quantity, at ?? Now, 1, "PN1");
        var opened = StockLots.Receive(movement, lot, Today.AddDays(days), _lots).WithId(_nextLotId++);
        _lots.Add(opened);
        return opened;
    }

    private StockMovement Sell(decimal quantity, IEnumerable<StockLot>? preferred = null)
    {
        var movement = Move(StockMovementType.Sale, -quantity);
        StockLots.Consume(movement, _lots, preferred);
        return movement;
    }

    private void AssertReconciles() =>
        Assert.True(_lots.Sum(l => l.Quantity) + StockLots.UntrackedQuantity(_milk.StockQuantity, _lots) == Math.Max(_milk.StockQuantity, 0));

    [Fact]
    public void Receiving_opens_a_lot_with_the_whole_quantity_and_records_it_on_the_movement()
    {
        var lot = Receive(24, " a1 ", 30);

        Assert.Equal(("A1", (DateOnly?)Today.AddDays(30), 24m, 24m, "PN1"), (lot.LotNumber, lot.ExpiryDate, lot.ReceivedQuantity, lot.Quantity, lot.ReferenceCode));
        Assert.Equal(0, StockLots.UntrackedQuantity(_milk.StockQuantity, _lots));
        Assert.Equal("Lô A1 · HSD 29/01/2027", lot.Display);
    }

    [Fact]
    public void A_lot_needs_a_number_or_an_expiry_date_and_sane_values()
    {
        var movement = Move(StockMovementType.GoodsReceipt, 5);
        Assert.Equal("lot.empty", Assert.Throws<DomainException>(() => StockLots.Receive(movement, "  ", null, _lots)).Code);
        Assert.Equal("lot.number", Assert.Throws<DomainException>(() => StockLots.Receive(movement, new string('X', 33), null, _lots)).Code);
        Assert.Equal("lot.expiry", Assert.Throws<DomainException>(() => StockLots.Receive(movement, null, new DateOnly(2205, 1, 1), _lots)).Code);
        Assert.NotNull(StockLots.Receive(movement, new string('X', 32), null, _lots));
    }

    [Fact]
    public void Sales_take_untracked_stock_first_then_the_earliest_expiry()
    {
        Move(StockMovementType.Opening, 5); // stock from before lots were recorded
        var late = Receive(10, "LATE", 60);
        var early = Receive(10, "EARLY", 20);

        var sale = Sell(8);

        Assert.Equal((10m, 7m), (late.Quantity, early.Quantity));
        Assert.Equal([(early.Id, -3m)], sale.Lots.Select(a => (a.Lot!.Id, a.Quantity)));
        AssertReconciles();
    }

    [Fact]
    public void Lots_without_expiry_go_after_dated_lots_and_ties_go_by_receipt_time()
    {
        var undated = StockLots.Receive(StockMovement.Apply(_milk, StockMovementType.GoodsReceipt, 5, Now.AddDays(-9), 1), "ND", null, _lots).WithId(9);
        _lots.Add(undated);
        var older = Receive(5, "OLD", 30, Now.AddDays(-5));
        var newer = Receive(5, "NEW", 30);

        Assert.Equal(["OLD", "NEW", "ND"], StockLots.FefoOrder(_lots).Select(l => l.LotNumber));
        Sell(7);
        Assert.Equal((0m, 3m, 5m), (older.Quantity, newer.Quantity, undated.Quantity));
    }

    [Fact]
    public void Selling_more_than_the_lots_hold_empties_them_and_stock_goes_negative()
    {
        var lot = Receive(3, "A", 10);
        var sale = Sell(5);

        Assert.Equal((0m, -2m), (lot.Quantity, _milk.StockQuantity));
        Assert.Equal(-3m, sale.Lots.Sum(a => a.Quantity));
        AssertReconciles();
    }

    [Fact]
    public void A_delivery_after_overselling_holds_only_what_is_left()
    {
        Sell(4); // stock −4
        var lot = Receive(10, "A", 10);

        Assert.Equal((10m, 6m, 6m), (lot.ReceivedQuantity, lot.Quantity, _milk.StockQuantity));
        AssertReconciles();
    }

    [Fact]
    public void A_fully_oversold_delivery_opens_an_empty_lot_without_an_allocation()
    {
        Sell(12);
        var movement = StockMovement.Apply(_milk, StockMovementType.GoodsReceipt, 10, Now, 1, "PN2");
        var lot = StockLots.Receive(movement, "A", Today, _lots);

        Assert.Equal((0m, false), (lot.Quantity, lot.IsOpen));
        Assert.Empty(movement.Lots);
    }

    [Fact]
    public void Preferred_lots_are_taken_before_untracked_stock_and_other_lots()
    {
        Move(StockMovementType.Opening, 5);
        var early = Receive(10, "EARLY", 5);
        var returned = Receive(10, "RET", 90);

        var back = Move(StockMovementType.SupplierReturn, -12);
        StockLots.Consume(back, _lots, [returned]);

        // 10 from the receipt's own lot, then the 2 left come from untracked stock (oldest), not from EARLY.
        Assert.Equal((0m, 10m, 3m), (returned.Quantity, early.Quantity, StockLots.UntrackedQuantity(_milk.StockQuantity, _lots)));
        AssertReconciles();
    }

    [Fact]
    public void Restore_puts_back_at_most_what_each_lot_gave_earliest_expiry_first()
    {
        var a = Receive(5, "A", 10);
        var b = Receive(5, "B", 40);
        Sell(8); // A 5, B 3

        var back = Move(StockMovementType.CustomerReturn, 6);
        StockLots.Restore(back, [(a, 5m), (b, 3m)], _lots);

        Assert.Equal((5m, 3m), (a.Quantity, b.Quantity)); // A back to 5, B gets 1 of its 3
        Assert.Equal([("A", 5m), ("B", 1m)], back.Lots.Select(l => (l.Lot!.LotNumber!, l.Quantity)));
        AssertReconciles();
    }

    [Fact]
    public void Restore_ignores_other_products_and_the_rest_stays_untracked()
    {
        var a = Receive(5, "A", 10);
        Sell(5);
        var otherProductLot = StockLots.Receive(
            StockMovement.Apply(new Product("X", "Khác", 1, "cái", 1, 2).WithId(2), StockMovementType.GoodsReceipt, 4, Now, 1), "Z", null, []);

        var back = Move(StockMovementType.SaleVoid, 7);
        StockLots.Restore(back, [(a, 5m), (otherProductLot, 4m)], _lots);

        Assert.Equal((5m, 4m, 2m), (a.Quantity, otherProductLot.Quantity, StockLots.UntrackedQuantity(_milk.StockQuantity, _lots)));
    }

    [Fact]
    public void Restore_while_stock_stays_negative_puts_nothing_into_lots()
    {
        var a = Receive(2, "A", 10);
        Sell(6); // A emptied, stock −4
        var back = Move(StockMovementType.SaleVoid, 1); // −3

        StockLots.Restore(back, [(a, 2m)], _lots);

        Assert.Equal(0m, a.Quantity);
        Assert.Empty(back.Lots);
    }

    [Fact]
    public void Lots_that_drifted_above_stock_are_trimmed_on_the_next_movement()
    {
        var a = Receive(10, "A", 10);
        _milk.AdjustStock(-6); // a change that bypassed the lots (should not happen – the next movement heals it)

        var sale = Sell(1);

        Assert.Equal((3m, 3m), (_milk.StockQuantity, a.Quantity));
        Assert.Equal(-7m, sale.Lots.Sum(l => l.Quantity));
    }

    [Fact]
    public void Consume_and_restore_check_the_movement_direction()
    {
        Assert.Throws<InvalidOperationException>(() => StockLots.Consume(Move(StockMovementType.GoodsReceipt, 1), _lots));
        Assert.Throws<InvalidOperationException>(() => StockLots.Restore(Move(StockMovementType.Sale, -1), [], _lots));
        Assert.Throws<InvalidOperationException>(() => StockLots.Receive(Move(StockMovementType.Sale, -1), "A", null, _lots));
    }

    [Theory]
    [InlineData(-1, true, -1)]
    [InlineData(0, false, 0)]
    [InlineData(3, false, 3)]
    public void Expiry_day_itself_is_still_sellable(int days, bool expired, int daysLeft)
    {
        var lot = Receive(1, "A", days);
        Assert.Equal((expired, (int?)daysLeft), (lot.IsExpiredOn(Today), lot.DaysToExpiry(Today)));
    }

    [Fact]
    public void Goods_receipt_lines_carry_the_lot_and_refuse_expired_goods_on_completion()
    {
        var receipt = new GoodsReceipt("PN261230-0001", 1, 1, Now);
        receipt.AddLine(_milk, 10, 7_000);
        receipt.SetLineLot(_milk.Id, " lo-9 ", Today.AddDays(-1));
        var line = receipt.Lines.Single();
        Assert.Equal(("LO-9", true), (line.LotNumber, line.HasLot));

        var products = new Dictionary<int, Product> { [_milk.Id] = _milk };
        Assert.Equal("receipt.expiry", Assert.Throws<DomainException>(() => receipt.Complete(products, Now, 1, Today)).Code);
        Assert.Equal(0m, _milk.StockQuantity); // nothing posted

        receipt.SetLineLot(_milk.Id, null, Today);
        Assert.Single(receipt.Complete(products, Now, 1, Today));
        Assert.Throws<DomainException>(() => receipt.SetLineLot(_milk.Id, "X", null)); // completed
    }

    [Fact]
    public void A_line_lot_number_that_is_too_long_leaves_the_line_unchanged()
    {
        var receipt = new GoodsReceipt("PN261230-0001", 1, 1, Now);
        receipt.AddLine(_milk, 10, 7_000);
        receipt.SetLineLot(_milk.Id, "A", Today);

        Assert.Throws<DomainException>(() => receipt.SetLineLot(_milk.Id, new string('B', 40), Today.AddDays(5)));
        Assert.Equal(("A", (DateOnly?)Today), (receipt.Lines[0].LotNumber, receipt.Lines[0].ExpiryDate));
    }
}

public sealed class NegativeStockRecoveryTests
{
    [Fact]
    public void Goods_received_after_overselling_are_posted_even_if_stock_stays_negative()
    {
        var milk = new Product("SUA01", "Sữa tươi", 1, "hộp", 7_000, 9_000).WithId(1);
        var now = new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.FromHours(7));
        StockMovement.Apply(milk, StockMovementType.Sale, -12, now, 1, allowNegative: true);

        var receipt = new GoodsReceipt("PN261230-0001", 1, 1, now);
        receipt.AddLine(milk, 10, 7_000);
        var posted = Assert.Single(receipt.Complete(new Dictionary<int, Product> { [1] = milk }, now, 1));

        Assert.Equal((-2m, 10m), (milk.StockQuantity, posted.Movement.Quantity));
        Assert.Throws<DomainException>(() => milk.AdjustStock(-1)); // going further down still needs allowNegative
        milk.AdjustStock(1);
        Assert.Equal(-1m, milk.StockQuantity);
    }
}
