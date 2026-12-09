using GroceryPOS.Application.Catalog;
using GroceryPOS.Application.Common;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Presentation.Catalog;
using GroceryPOS.Presentation.Mvp;

namespace GroceryPOS.Presentation.Tests;

internal sealed class FakePriceHistoryService : IPriceHistoryService
{
    public List<PriceHistoryEntry> Items { get; } = new();
    public Error? FailWith { get; set; }
    public Exception? Throw { get; set; }
    public List<(int ProductId, DateTimeOffset? From, DateTimeOffset? To)> Calls { get; } = new();

    /// <summary>When set, the next call waits for this task (to test out-of-order loads).</summary>
    public TaskCompletionSource? Gate { get; set; }

    public async Task<Result<IReadOnlyList<PriceHistoryEntry>>> ListByProductAsync(
        int productId, DateTimeOffset? from = null, DateTimeOffset? to = null, CancellationToken cancellationToken = default)
    {
        Calls.Add((productId, from, to));
        var snapshot = Items.Where(e => (from is null || e.ChangedAt >= from) && (to is null || e.ChangedAt < to)).ToList();
        if (Gate is { } gate)
        {
            Gate = null;
            await gate.Task;
        }

        if (Throw is { } ex)
        {
            throw ex;
        }

        return FailWith is { } error
            ? Result.Failure<IReadOnlyList<PriceHistoryEntry>>(error)
            : Result.Success<IReadOnlyList<PriceHistoryEntry>>(snapshot);
    }
}

public sealed class PriceHistoryPresenterTests
{
    private sealed class FakeView : RecordingView, IPriceHistoryView
    {
        public int Renders { get; private set; }

        public void Render() => Renders++;
    }

    private static readonly TimeSpan Vn = TimeSpan.FromHours(7);

    // Current prices: cost 6.500, sell 8.000.
    private static readonly ProductListItem Milk = ProductListPresenterTests.Milk;

    private static PriceHistoryEntry Entry(int id, DateTimeOffset at, decimal oldCost, decimal newCost, decimal oldSell, decimal newSell, string? by = "admin", string source = "Sửa tay") =>
        new(id, at, oldCost, newCost, oldSell, newSell, by, source, null);

    private static (TestHost Host, PriceHistoryPresenter Presenter, FakeView View) Create()
    {
        var host = new TestHost(Permissions.ProductsView);
        var presenter = host.Get<PriceHistoryPresenter>().For(Milk);
        var view = new FakeView();
        presenter.Attach(view);
        return (host, presenter, view);
    }

    [Theory]
    [InlineData(7_500, 8_000, "+500 ₫ (+6,7 %)")]
    [InlineData(8_000, 7_500, "−500 ₫ (−6,3 %)")]
    [InlineData(8_000, 8_000, "–")]
    [InlineData(0, 6_500, "mới")]
    public void Change_is_worded_in_dong_and_percent(decimal oldPrice, decimal newPrice, string expected)
    {
        Assert.Equal(expected, PriceHistoryPresenter.Change(oldPrice, newPrice).Replace(' ', ' '));
    }

    [Fact]
    public async Task Opens_on_the_whole_history_newest_first_in_store_time()
    {
        var (host, presenter, view) = Create();
        host.PriceHistory.Items.Add(Entry(1, new DateTimeOffset(2026, 3, 1, 2, 0, 0, TimeSpan.Zero), 6_000, 6_000, 7_500, 8_000));
        host.PriceHistory.Items.Add(Entry(2, new DateTimeOffset(2026, 11, 10, 20, 30, 0, TimeSpan.Zero), 6_000, 6_500, 8_000, 8_000, by: null, source: "Nhập hàng"));

        await presenter.LoadAsync();

        Assert.Equal(PriceHistoryPeriod.All, presenter.Period);
        var call = Assert.Single(host.PriceHistory.Calls);
        Assert.Equal((7, (DateTimeOffset?)null, (DateTimeOffset?)null), call);
        Assert.Equal([2, 1], presenter.Rows.Select(r => r.ChangedAt.Month == 11 ? 2 : 1));
        Assert.Equal(new DateTime(2026, 11, 11, 3, 30, 0), presenter.Rows[0].ChangedAt);
        Assert.Equal("hệ thống", presenter.Rows[0].ChangedBy);
        Assert.Equal("–", presenter.Rows[0].SellChange);
        Assert.Equal("Lần đổi gần nhất: 11/11/2026 03:30 (Nhập hàng).", presenter.Status.Text);
        Assert.True(view.Renders >= 2);
        Assert.Equal("Lịch sử giá – Sữa tươi Vinamilk 180ml", presenter.Title);
        Assert.Equal("SUA01 – Sữa tươi Vinamilk 180ml (hộp)", presenter.Heading);
    }

    [Fact]
    public async Task Cards_show_current_prices_and_how_they_moved()
    {
        var (host, presenter, _) = Create();
        host.PriceHistory.Items.Add(Entry(1, new DateTimeOffset(2026, 3, 1, 9, 0, 0, Vn), 6_000, 6_000, 7_500, 7_800));
        host.PriceHistory.Items.Add(Entry(2, new DateTimeOffset(2026, 5, 1, 9, 0, 0, Vn), 6_000, 6_000, 7_800, 8_000));
        host.PriceHistory.Items.Add(Entry(3, new DateTimeOffset(2026, 6, 1, 9, 0, 0, Vn), 6_000, 6_500, 8_000, 8_000));

        await presenter.LoadAsync();

        Assert.Equal("3", presenter.Count.Value);
        Assert.Equal("giá bán 2 · giá vốn 1", presenter.Count.Note);
        Assert.Equal("8.000 ₫", presenter.SellPrice.Value.Replace(' ', ' '));
        Assert.Equal("từ 7.500 ₫ · +500 ₫ (+6,7 %)", presenter.SellPrice.Note.Replace(' ', ' '));
        Assert.Equal(Tone.Warning, presenter.SellPrice.Tone);
        Assert.Equal("từ 6.000 ₫ · +500 ₫ (+8,3 %)", presenter.CostPrice.Note.Replace(' ', ' '));
        Assert.Equal("18,8 %", presenter.Margin.Value.Replace(' ', ' '));
        Assert.Equal(Tone.Normal, presenter.Margin.Tone);
    }

    [Fact]
    public async Task A_change_at_a_loss_is_flagged_and_an_unchanged_price_says_so()
    {
        var (host, presenter, _) = Create();
        host.PriceHistory.Items.Add(Entry(1, new DateTimeOffset(2026, 6, 1, 9, 0, 0, Vn), 6_000, 8_200, 8_000, 8_000, source: "Nhập hàng"));

        await presenter.LoadAsync();

        var row = Assert.Single(presenter.Rows);
        Assert.Equal(Tone.Danger, row.MarginTone);
        Assert.Equal("không đổi trong kỳ", presenter.SellPrice.Note);
        Assert.Equal(Tone.Muted, presenter.SellPrice.Tone);
    }

    [Fact]
    public async Task Quick_periods_query_store_days()
    {
        var (host, presenter, _) = Create();

        await presenter.SelectPeriodAsync(PriceHistoryPeriod.Last30Days);

        Assert.Equal(new DateTime(2026, 10, 22), presenter.From);
        Assert.Equal(new DateTime(2026, 11, 20), presenter.To);
        var call = host.PriceHistory.Calls[^1];
        Assert.Equal(new DateTimeOffset(2026, 10, 22, 0, 0, 0, Vn), call.From);
        Assert.Equal(new DateTimeOffset(2026, 11, 21, 0, 0, 0, Vn), call.To);
        Assert.Equal("Không có thay đổi giá nào trong khoảng thời gian này.", presenter.Status.Text);

        await presenter.SelectPeriodAsync(PriceHistoryPeriod.ThisYear);
        Assert.Equal(new DateTime(2026, 1, 1), presenter.From);

        await presenter.SelectPeriodAsync(PriceHistoryPeriod.All);
        Assert.Null(presenter.From);
        Assert.Null(host.PriceHistory.Calls[^1].To);
        Assert.Equal("Chưa có thay đổi giá nào.", presenter.Status.Text);
    }

    [Fact]
    public async Task Typed_dates_switch_to_custom_and_a_reversed_range_is_refused()
    {
        var (host, presenter, _) = Create();

        await presenter.SetRangeAsync(new DateTime(2026, 11, 1), null);
        Assert.Equal(PriceHistoryPeriod.Custom, presenter.Period);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 0, 0, 0, Vn), host.PriceHistory.Calls[^1].From);
        Assert.Null(host.PriceHistory.Calls[^1].To);

        var calls = host.PriceHistory.Calls.Count;
        await presenter.SetRangeAsync(new DateTime(2026, 11, 10), new DateTime(2026, 11, 5));
        Assert.Equal(PriceHistoryPresenter.RangeError, presenter.DateError);
        Assert.Equal((PriceHistoryPresenter.RangeError, Tone.Danger), presenter.Status);
        Assert.Equal(calls, host.PriceHistory.Calls.Count);

        await presenter.SetRangeAsync(null, null);
        Assert.Equal(PriceHistoryPeriod.All, presenter.Period);
        Assert.Null(presenter.DateError);
    }

    [Fact]
    public async Task Failures_and_exceptions_are_shown_on_the_status_line()
    {
        var (host, presenter, _) = Create();
        host.PriceHistory.FailWith = Error.Forbidden();

        await presenter.LoadAsync();
        Assert.Equal(Tone.Danger, presenter.Status.Tone);
        Assert.Empty(presenter.Rows);

        host.PriceHistory.FailWith = null;
        host.PriceHistory.Throw = new InvalidOperationException("database is locked");
        await presenter.LoadAsync();
        Assert.Equal(("Không tải được lịch sử giá: database is locked", Tone.Danger), presenter.Status);
    }

    [Fact]
    public async Task A_slow_earlier_load_does_not_overwrite_the_newer_one()
    {
        var (host, presenter, _) = Create();
        host.PriceHistory.Items.Add(Entry(1, new DateTimeOffset(2026, 3, 1, 9, 0, 0, Vn), 6_000, 6_000, 7_500, 8_000));
        var gate = new TaskCompletionSource();
        host.PriceHistory.Gate = gate;

        var slow = presenter.LoadAsync(); // whole history, held back
        await presenter.SelectPeriodAsync(PriceHistoryPeriod.Last30Days); // nothing in the last 30 days
        gate.SetResult();
        await slow;

        Assert.Empty(presenter.Rows);
        Assert.Equal(PriceHistoryPeriod.Last30Days, presenter.Period);
    }

    [Fact]
    public async Task Nothing_is_rendered_after_the_window_closed()
    {
        var (_, presenter, view) = Create();
        view.IsAlive = false;

        await presenter.LoadAsync();

        Assert.Equal(0, view.Renders);
        Assert.False(presenter.HasLoaded);
    }
}
