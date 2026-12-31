using GroceryPOS.Application.Common;
using GroceryPOS.Application.Inventory;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Inventory;
using GroceryPOS.Presentation.Dashboard;
using GroceryPOS.Presentation.Inventory;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Application.Reports;

namespace GroceryPOS.Presentation.Tests;

public sealed class LotWriteOffPresenterTests
{
    private sealed class FakeWriteOffView : RecordingView, ILotWriteOffView
    {
        public decimal TypedQuantity { get; set; }
        public int QuantityFocused { get; private set; }

        public decimal CommitQuantity() => TypedQuantity;

        public void FocusQuantity() => QuantityFocused++;
    }

    private static readonly ExpiringLotItem Expired = new(
        7, 1, "SP001", "Sữa tươi", "hộp", true, "L1", new DateOnly(2026, 12, 29), -2, 6, 7_000, "PN261201-0001", DateTimeOffset.UnixEpoch);

    private static (TestHost Host, LotWriteOffPresenter Presenter, FakeWriteOffView View) Create()
    {
        var host = new TestHost(Permissions.InventoryAdjust);
        host.Inventory.Expiry = new ExpiryOverview(new DateOnly(2026, 12, 31), 30, [Expired]);
        var presenter = host.Get<LotWriteOffPresenter>().For(Expired);
        var view = new FakeWriteOffView { TypedQuantity = 6 };
        presenter.Attach(view);
        return (host, presenter, view);
    }

    [Fact]
    public void Starts_with_the_whole_lot_and_describes_it()
    {
        var (host, presenter, _) = Create();
        using var _h = host;

        Assert.Equal(6, presenter.Quantity);
        Assert.Equal("SP001 – Sữa tươi", presenter.Heading);
        Assert.Equal("Lô L1 · HSD 29/12/2026 · quá hạn 2 ngày · phiếu nhập PN261201-0001", presenter.LotText);
        Assert.StartsWith("Còn trong lô: 6 hộp · giá vốn 7.000", presenter.LotStockText);
        Assert.Equal("Số lượng hủy (hộp)", presenter.QuantityCaption);
        Assert.True(presenter.CanSave);
        Assert.Equal(Tone.Danger, presenter.Preview.Tone);
        Assert.Contains("Hủy 6 hộp", presenter.Preview.Text);
        Assert.Contains("42.000", presenter.Preview.Text);
        Assert.Contains("Lô sẽ hết tồn", presenter.Preview.Text);
    }

    [Fact]
    public void Preview_blocks_zero_and_more_than_the_lot_and_tells_what_is_left()
    {
        var (host, presenter, _) = Create();
        using var _h = host;

        presenter.SetQuantity(0);
        Assert.False(presenter.CanSave);
        Assert.Equal(Tone.Muted, presenter.Preview.Tone);

        presenter.SetQuantity(6.5m);
        Assert.False(presenter.CanSave);
        Assert.Equal("Lô chỉ còn 6 hộp – không thể hủy 6,5.", presenter.Preview.Text);

        presenter.SetQuantity(2.0004m); // rounded to 3 decimals like the stock ledger
        Assert.Equal(2m, presenter.Quantity);
        Assert.Contains("Lô còn lại 4 hộp", presenter.Preview.Text);
        Assert.Equal(14_000m, presenter.CostValue);
    }

    [Fact]
    public async Task Save_sends_the_committed_quantity_and_note_for_exactly_this_lot()
    {
        var (host, presenter, view) = Create();
        using var _h = host;
        view.TypedQuantity = 4;
        presenter.SetNote("  bỏ khỏi kệ ");

        Assert.Null(await presenter.SaveAsync());

        var request = host.Inventory.WriteOffs.Single();
        Assert.Equal((7, 4m), (request.Lines.Single().LotId, request.Lines.Single().Quantity));
        Assert.Equal("bỏ khỏi kệ", request.Note);
        Assert.Equal(28_000m, presenter.WrittenOff!.TotalValue);
    }

    [Fact]
    public async Task Save_refuses_a_bad_quantity_locally_and_returns_service_errors()
    {
        var (host, presenter, view) = Create();
        using var _h = host;

        view.TypedQuantity = 0;
        Assert.Equal("Nhập số lượng hàng hết hạn cần hủy.", await presenter.SaveAsync());
        Assert.Equal(1, view.QuantityFocused);
        Assert.Empty(host.Inventory.WriteOffs);

        view.TypedQuantity = 6;
        host.Inventory.FailWriteOffWith = Error.Conflict("Lô L1 chỉ còn 3");
        Assert.Equal("Lô L1 chỉ còn 3", await presenter.SaveAsync());
        Assert.Null(presenter.WrittenOff);
    }
}

public sealed class StockAdjustmentFefoHintTests
{
    private sealed class FakeAdjustmentView : RecordingView, IStockAdjustmentView
    {
        public decimal CommitQuantity() => 0;

        public void FocusQuantity()
        {
        }
    }

    private static readonly StockItem Milk = new(1, "SP001", "8930001", "Sữa tươi", 1, "Sữa", "hộp", 10, 2, 7_000, 9_000, true);

    private static StockLotDto Lot(int id, string number, int days, decimal quantity) =>
        new(id, number, new DateOnly(2026, 12, 31).AddDays(days), DateTimeOffset.UnixEpoch.AddDays(id), "PN1", quantity, quantity, days);

    private static (TestHost Host, StockAdjustmentPresenter Presenter) Create(ProductLots? lots)
    {
        var host = new TestHost(Permissions.InventoryAdjust, Permissions.InventoryView);
        host.Inventory.Stock.Add(Milk);
        if (lots is not null)
        {
            host.Inventory.Lots[1] = lots;
        }

        var presenter = host.Get<StockAdjustmentPresenter>().For(Milk);
        presenter.Attach(new FakeAdjustmentView());
        return (host, presenter);
    }

    [Fact]
    public async Task A_decrease_names_the_stock_it_takes_in_fefo_order()
    {
        var (host, presenter) = Create(new ProductLots(1, "SP001", "Sữa tươi", "hộp", 10, 3, [Lot(1, "A", 5, 4), Lot(2, "B", 40, 3)]));
        using var _ = host;

        presenter.SetQuantity(5);
        Assert.Null(presenter.FefoHint); // lots not loaded yet

        await presenter.LoadLotsAsync();
        Assert.Equal("Xuất theo FEFO: 3 hộp chưa theo lô, 2 hộp Lô A · HSD 05/01/2027", presenter.FefoHint);
        Assert.EndsWith("Xuất theo FEFO: 3 hộp chưa theo lô, 2 hộp Lô A · HSD 05/01/2027", presenter.Preview.Text);

        presenter.SetQuantity(2);
        Assert.Null(presenter.FefoHint); // only untracked stock

        presenter.SetQuantity(20);
        Assert.Null(presenter.FefoHint); // blocked: more than in stock

        presenter.SetReason(StockAdjustmentReason.Found);
        presenter.SetQuantity(5);
        Assert.Null(presenter.FefoHint); // increases are untracked
    }

    [Fact]
    public async Task Expired_reason_with_expired_lots_and_untracked_stock_points_to_the_lot_write_off()
    {
        var lots = new ProductLots(1, "SP001", "Sữa tươi", "hộp", 10, 3, [Lot(1, "A", -1, 4), Lot(2, "B", 40, 3)]);
        var (host, presenter) = Create(lots);
        using var _ = host;
        await presenter.LoadLotsAsync();

        presenter.SetReason(StockAdjustmentReason.Expired);
        presenter.SetQuantity(4);
        Assert.Contains("Có 1 lô đã hết hạn", presenter.FefoHint);
        Assert.Contains("Hủy hàng hết hạn", presenter.FefoHint);

        // Without untracked stock the adjustment already takes the expired lot first.
        var (host2, plain) = Create(lots with { UntrackedQuantity = 0, StockQuantity = 7 });
        using var _2 = host2;
        await plain.LoadLotsAsync();
        plain.SetReason(StockAdjustmentReason.Expired);
        plain.SetQuantity(4);
        Assert.Equal("Xuất theo FEFO: 4 hộp Lô A · HSD 30/12/2026 (đã hết hạn)", plain.FefoHint);
    }

    [Fact]
    public async Task A_failed_lot_load_only_leaves_the_hint_out()
    {
        var (host, presenter) = Create(null);
        using var _ = host;
        host.Inventory.FailLotsWith = Error.Validation("Hỏng");

        await presenter.LoadLotsAsync();
        presenter.SetQuantity(5);

        Assert.Null(presenter.Lots);
        Assert.Null(presenter.FefoHint);
        Assert.StartsWith("Tồn: 10 → 5 hộp", presenter.Preview.Text);
    }
}

public sealed class DashboardExpiryCardTests
{
    [Fact]
    public void Expired_lots_make_the_card_red_with_their_value()
    {
        var card = DashboardBoard.ExpiryCard(new ExpiryAlert(30, 2, 120_000, 3, 50_000, new DateOnly(2027, 1, 5)));
        Assert.Equal(("Hạn sử dụng", "2 lô đã hết hạn", Tone.Danger), (card.Caption, card.Value, card.Accent));
        Assert.Equal("Giá vốn 120.000 ₫ – cần hủy · thêm 3 lô sắp hết hạn", card.Note!.Replace('\u00a0', ' '));
    }

    [Fact]
    public void Expiring_lots_make_it_amber_with_the_nearest_date_and_none_green()
    {
        var soon = DashboardBoard.ExpiryCard(new ExpiryAlert(15, 0, 0, 4, 50_000, new DateOnly(2027, 1, 5)));
        Assert.Equal(("4 lô sắp hết hạn", "Trong 15 ngày tới · gần nhất HSD 05/01/2027", Tone.Warning), (soon.Value, soon.Note, soon.Accent));

        var none = DashboardBoard.ExpiryCard(ExpiryAlert.None(30));
        Assert.Equal(("Không có", "Không lô nào hết hạn trong 30 ngày tới", Tone.Success), (none.Value, none.Note, none.Accent));
    }
}
