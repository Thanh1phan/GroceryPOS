using GroceryPOS.Application.Common;
using GroceryPOS.Application.Sales;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Sales;

namespace GroceryPOS.Presentation.Tests;

/// <summary>Kiểm tra giá (F12) and Đơn đang chờ (F11) dialogs of the POS screen.</summary>
public sealed class PosDialogPresenterTests
{
    private static readonly TimeSpan Vn = TimeSpan.FromHours(7);
    private static readonly PosProductDto Milk = new(1, "SUA01", "8934673000011", "Sữa tươi 1L", "hộp", 32_000, 8, 50, false);
    private static readonly PosProductDto Eggs = new(2, "TRUNG", null, "Trứng gà", "vỉ", 30_000, 0, 2, true);

    // ---- Kiểm tra giá --------------------------------------------------------------------------

    private sealed class FakePriceView : RecordingView, IPriceCheckView
    {
        public int Renders { get; private set; }
        public int ScanSelections { get; private set; }

        public void Render() => Renders++;

        public void SelectScan() => ScanSelections++;
    }

    private static (TestHost Host, PriceCheckPresenter Presenter, FakePriceView View) CreatePriceCheck()
    {
        var host = new TestHost();
        host.PosLookup.ByCode["SUA01"] = Milk;
        host.PosLookup.ByCode["8934673000011"] = Milk;
        host.PosLookup.ByCode["TRUNG"] = Eggs;
        var presenter = host.Get<PriceCheckPresenter>().For(allowAdd: true);
        var view = new FakePriceView();
        presenter.Attach(view);
        return (host, presenter, view);
    }

    [Fact]
    public async Task Price_check_shows_price_codes_and_stock()
    {
        var (host, presenter, view) = CreatePriceCheck();
        using var _ = host;
        Assert.Equal(PriceCheckPresenter.EmptyText, presenter.Card.Name);
        Assert.False(presenter.Card.CanAdd);

        await presenter.CheckAsync(" 8934673000011 ");

        var card = presenter.Card;
        Assert.Equal("Sữa tươi 1L", card.Name);
        Assert.Equal("Mã SUA01 · Mã vạch 8934673000011", card.Codes);
        Assert.Equal("32.000 ₫", card.Price);
        Assert.Equal("/ hộp · VAT 8% (đã gồm trong giá)", card.Details);
        Assert.Null(card.LineTotal);
        Assert.Equal(("Còn 50 hộp", Tone.Success), (card.Stock, card.StockTone));
        Assert.True(card.CanAdd);
        Assert.Equal(1, view.ScanSelections);
    }

    [Fact]
    public async Task Price_check_quantity_prefix_shows_the_line_total_and_warns_when_stock_is_short()
    {
        var (host, presenter, _) = CreatePriceCheck();
        using var _h = host;

        await presenter.CheckAsync("3*TRUNG");

        Assert.Equal("3 vỉ × 30.000 ₫ = 90.000 ₫", presenter.Card.LineTotal);
        Assert.Equal(("Không đủ · chỉ còn 2 vỉ", Tone.Warning), (presenter.Card.Stock, presenter.Card.StockTone));
        Assert.Equal("scan:TRUNG", host.PosLookup.Calls.Single());

        Assert.True(await presenter.AddAsync());
        Assert.Equal(new PriceCheckPick(Eggs, 3), presenter.Selected);
    }

    [Fact]
    public async Task Price_check_not_found_shows_the_reason_in_red()
    {
        var (host, presenter, _) = CreatePriceCheck();
        using var _h = host;
        await presenter.CheckAsync("SUA01");

        await presenter.CheckAsync("XYZ");

        Assert.Equal(("Không tìm thấy sản phẩm có mã \"XYZ\".", Tone.Danger), (presenter.Card.Name, presenter.Card.NameTone));
        Assert.Null(presenter.Card.Stock);
        Assert.False(presenter.Card.CanAdd);
        Assert.False(await presenter.AddAsync());
    }

    [Fact]
    public async Task Price_check_newest_scan_wins_over_a_slow_earlier_lookup()
    {
        var (host, presenter, _) = CreatePriceCheck();
        using var _h = host;
        var slow = new TaskCompletionSource();
        host.PosLookup.BeforeScanReturns["SUA01"] = () => slow.Task;

        var first = presenter.CheckAsync("SUA01");
        Assert.True(presenter.Card.IsLooking);
        Assert.False(presenter.Card.CanAdd);
        await presenter.CheckAsync("TRUNG");
        Assert.True(presenter.Card.IsLooking); // the milk lookup is still running
        slow.SetResult();
        await first;

        Assert.Equal("Trứng gà", presenter.Card.Name);
        Assert.False(presenter.Card.IsLooking);
        Assert.True(presenter.Card.CanAdd);
    }

    [Fact]
    public async Task Price_check_add_refuses_while_a_scan_is_still_being_looked_up()
    {
        var (host, presenter, _) = CreatePriceCheck();
        using var _h = host;
        await presenter.CheckAsync("SUA01");
        var slow = new TaskCompletionSource();
        host.PosLookup.BeforeScanReturns["TRUNG"] = () => slow.Task;

        var pending = presenter.CheckAsync("TRUNG");
        Assert.False(await presenter.AddAsync());
        slow.SetResult();
        await pending;

        Assert.Null(presenter.Selected);
        Assert.Equal("Trứng gà", presenter.Card.Name);
    }

    [Fact]
    public async Task Price_check_add_re_reads_the_price_and_asks_again_when_it_changed()
    {
        var (host, presenter, _) = CreatePriceCheck();
        using var _h = host;
        await presenter.CheckAsync("SUA01");
        host.PosLookup.ByCode["SUA01"] = Milk with { SellPrice = 34_000 };

        Assert.False(await presenter.AddAsync());

        Assert.Null(presenter.Selected);
        Assert.Equal("34.000 ₫", presenter.Card.Price);
        Assert.Equal(Tone.Warning, presenter.Card.NoteTone);
        Assert.Contains("Giá vừa đổi từ 32.000 ₫ thành 34.000 ₫", presenter.Card.Note);
        Assert.True(presenter.Card.CanAdd);

        Assert.True(await presenter.AddAsync());
        Assert.Equal(34_000, presenter.Selected!.Product.SellPrice);
        Assert.Equal(1, presenter.Selected.Quantity);
    }

    [Fact]
    public async Task Price_check_add_refuses_a_product_stopped_meanwhile()
    {
        var (host, presenter, _) = CreatePriceCheck();
        using var _h = host;
        await presenter.CheckAsync("SUA01");
        host.PosLookup.ByCode.Remove("SUA01");

        Assert.False(await presenter.AddAsync());

        Assert.Null(presenter.Selected);
        Assert.StartsWith("\"Sữa tươi 1L\" không còn bán được:", presenter.Card.Name);
        Assert.Equal(Tone.Danger, presenter.Card.NameTone);
        Assert.False(presenter.Card.CanAdd);
    }

    [Fact]
    public async Task Price_check_look_up_only_never_adds()
    {
        using var host = new TestHost();
        host.PosLookup.ByCode["SUA01"] = Milk;
        var presenter = host.Get<PriceCheckPresenter>().For(allowAdd: false);
        presenter.Attach(new FakePriceView());

        await presenter.CheckAsync("SUA01");

        Assert.False(presenter.Card.CanAdd);
        Assert.False(await presenter.AddAsync());
    }

    [Fact]
    public async Task Price_check_closed_view_is_not_updated()
    {
        var (host, presenter, view) = CreatePriceCheck();
        using var _h = host;
        var slow = new TaskCompletionSource();
        host.PosLookup.BeforeScanReturns["SUA01"] = () => slow.Task;
        var pending = presenter.CheckAsync("SUA01");
        var renders = view.Renders;

        view.IsAlive = false;
        slow.SetResult();
        await pending;

        Assert.Equal(renders, view.Renders);
        Assert.Equal(0, view.ScanSelections);
    }

    // ---- Đơn đang chờ ----------------------------------------------------------------------------

    private sealed class FakeParkedView : RecordingView, IParkedOrdersView
    {
        public IReadOnlyList<ParkedOrderRow> Rows { get; private set; } = [];
        public Guid? Selected { get; private set; }
        public int Renders { get; private set; }

        public void ShowRows(IReadOnlyList<ParkedOrderRow> rows, Guid? select)
        {
            Rows = rows;
            Selected = select;
        }

        public void Render() => Renders++;
    }

    private static (TestHost Host, ParkedOrdersPresenter Presenter, FakeParkedView View) CreateParked(bool cartBusy = false)
    {
        var host = new TestHost();
        var presenter = host.Get<ParkedOrdersPresenter>().For(cartBusy, Vn);
        var view = new FakeParkedView();
        presenter.Attach(view);
        return (host, presenter, view);
    }

    [Fact]
    public async Task Parked_list_is_oldest_first_with_ages_and_stale_orders_flagged()
    {
        var (host, presenter, view) = CreateParked();
        using var _h = host;
        var now = host.Clock.Now; // 20/11 10:00 (+07)
        host.ParkedOrders.Add("Chị Lan", now.AddMinutes(-5), lines: 3, total: 85_000, customer: "Nguyễn Thị Lan");
        host.ParkedOrders.Add("Đơn 1", now.AddHours(-20));

        await presenter.LoadAsync();

        Assert.Equal(["Đơn 1", "Chị Lan"], view.Rows.Select(r => r.Label));
        Assert.Equal("hôm qua 14:00", view.Rows[0].Age);
        Assert.True(view.Rows[0].IsStale);
        Assert.Equal(("5 phút trước", false, "Nguyễn Thị Lan", 3), (view.Rows[1].Age, view.Rows[1].IsStale, view.Rows[1].Customer, view.Rows[1].LineCount));
        Assert.Equal(2, presenter.Remaining);
        Assert.Equal(1, presenter.StaleCount);
        Assert.Equal(Tone.Warning, presenter.Summary.Tone);
        Assert.StartsWith("2 đơn đang chờ · 1 đơn lưu quá 12 giờ", presenter.Summary.Text);
        Assert.Equal("Xóa đơn cũ (1)", presenter.DiscardStaleText);
        Assert.True(presenter.CanDiscardStale);
    }

    [Fact]
    public async Task Parked_hint_and_empty_summary()
    {
        var (host, presenter, _) = CreateParked(cartBusy: true);
        using var _h = host;

        await presenter.LoadAsync();

        Assert.StartsWith("Đơn đang bán sẽ được lưu tạm", presenter.Hint);
        Assert.Equal(("Không có đơn nào đang chờ.", Tone.Muted), presenter.Summary);
        Assert.Equal(0, presenter.Remaining);
        Assert.False(presenter.CanDiscardStale);
    }

    [Fact]
    public async Task Parked_unreadable_list_is_shown_in_red_and_leaves_the_badge_alone()
    {
        var (host, presenter, view) = CreateParked();
        using var _h = host;
        host.ParkedOrders.ListThrows = new IOException("Tệp đang bị khóa");

        await presenter.LoadAsync();

        Assert.Null(presenter.Remaining);
        Assert.Empty(view.Rows);
        Assert.Equal(("Không đọc được danh sách đơn chờ: Tệp đang bị khóa", Tone.Danger), presenter.Summary);
    }

    [Fact]
    public async Task Parked_resume_needs_a_selected_row()
    {
        var (host, presenter, view) = CreateParked();
        using var _h = host;
        var order = host.ParkedOrders.Add("Chị Lan", host.Clock.Now);
        await presenter.LoadAsync();

        Assert.False(presenter.Resume(null));
        Assert.Null(presenter.Chosen);
        Assert.True(presenter.Resume(view.Rows[0]));
        Assert.Equal(order.Id, presenter.Chosen);
    }

    [Fact]
    public async Task Parked_discard_asks_in_red_and_keeps_the_cursor_on_the_next_order()
    {
        var (host, presenter, view) = CreateParked();
        using var _h = host;
        var now = host.Clock.Now;
        host.ParkedOrders.Add("A", now.AddMinutes(-30), lines: 2);
        host.ParkedOrders.Add("B", now.AddMinutes(-20));
        var c = host.ParkedOrders.Add("C", now.AddMinutes(-10));
        await presenter.LoadAsync();

        view.ConfirmAnswer = false;
        await presenter.DiscardAsync(view.Rows[0]);
        Assert.Equal(3, view.Rows.Count);
        Assert.Equal("Xóa đơn lưu tạm \"A\" (2 mặt hàng)? Khách sẽ phải quét lại từ đầu.", view.DangerQuestions.Single());

        view.ConfirmAnswer = true;
        await presenter.DiscardAsync(view.Rows[1]);

        Assert.Equal(["A", "C"], view.Rows.Select(r => r.Label));
        Assert.Equal(c.Id, view.Selected);
        Assert.Equal(2, presenter.Remaining);
        Assert.False(presenter.IsBusy);
    }

    [Fact]
    public async Task Parked_discard_of_an_order_resumed_elsewhere_warns_and_reloads()
    {
        var (host, presenter, view) = CreateParked();
        using var _h = host;
        var order = host.ParkedOrders.Add("A", host.Clock.Now);
        await presenter.LoadAsync();
        var row = view.Rows[0];
        await host.ParkedOrders.DiscardAsync(order.Id); // resumed on the other screen meanwhile

        await presenter.DiscardAsync(row);

        Assert.Equal("Đơn lưu tạm không còn (có thể đã được gọi lại hoặc xóa).", view.Warnings.Single());
        Assert.Empty(view.Rows);
        Assert.Equal(0, presenter.Remaining);
    }

    [Fact]
    public async Task Parked_discard_stale_removes_only_forgotten_orders()
    {
        var (host, presenter, view) = CreateParked();
        using var _h = host;
        var now = host.Clock.Now;
        host.ParkedOrders.Add("Cũ 1", now.AddDays(-2));
        var gone = host.ParkedOrders.Add("Cũ 2", now.AddHours(-13));
        host.ParkedOrders.Add("Mới", now.AddMinutes(-1));
        await presenter.LoadAsync();
        await host.ParkedOrders.DiscardAsync(gone.Id); // removed elsewhere: not an error

        await presenter.DiscardStaleAsync();

        Assert.Contains("Xóa 2 đơn lưu tạm quá 12 giờ (\"Cũ 1\", \"Cũ 2\")?", view.DangerQuestions.Single());
        Assert.Equal(["Mới"], view.Rows.Select(r => r.Label));
        Assert.Equal("Đã xóa 1 đơn lưu tạm cũ.", view.Successes.Single());
        Assert.Empty(view.Warnings);
        Assert.False(presenter.CanDiscardStale);
    }

    [Fact]
    public async Task Parked_discard_stale_reports_refusals()
    {
        var (host, presenter, view) = CreateParked();
        using var _h = host;
        var old = host.ParkedOrders.Add("Cũ", host.Clock.Now.AddDays(-1));
        host.ParkedOrders.DiscardErrors[old.Id] = Error.Forbidden();
        await presenter.LoadAsync();

        await presenter.DiscardStaleAsync();

        Assert.Empty(view.Successes);
        Assert.Equal("\"Cũ\": Bạn không có quyền thực hiện thao tác này.", view.Warnings.Single());
        Assert.Single(view.Rows);
    }

    [Fact]
    public async Task Parked_discard_stale_does_nothing_when_declined()
    {
        var (host, presenter, view) = CreateParked();
        using var _h = host;
        host.ParkedOrders.Add("Cũ", host.Clock.Now.AddDays(-1));
        await presenter.LoadAsync();
        view.ConfirmAnswer = false;

        await presenter.DiscardStaleAsync();

        Assert.Single(view.Rows);
        Assert.DoesNotContain(host.ParkedOrders.Calls, c => c.StartsWith("discard", StringComparison.Ordinal));
    }
}
