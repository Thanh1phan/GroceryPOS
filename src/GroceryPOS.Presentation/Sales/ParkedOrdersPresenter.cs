using GroceryPOS.Application.Common;
using GroceryPOS.Application.Sales;
using GroceryPOS.Presentation.Mvp;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Presentation.Sales;

/// <summary>One parked order as a grid row.</summary>
public sealed record ParkedOrderRow(
    Guid Id,
    string Label,
    string Preview,
    int LineCount,
    decimal Total,
    string Customer,
    string ParkedBy,
    string Age,
    bool IsStale)
{
    public static ParkedOrderRow From(ParkedOrder order, DateTimeOffset now, TimeSpan storeOffset) => new(
        order.Id,
        order.Label,
        order.Preview,
        order.LineCount,
        order.Total,
        order.CustomerName ?? string.Empty,
        order.ParkedByName,
        ParkedOrderRules.Age(order.ParkedAt, now, storeOffset),
        ParkedOrderRules.IsStale(order.ParkedAt, now));
}

/// <summary>The Đơn đang chờ dialog as seen by its presenter.</summary>
public interface IParkedOrdersView : IView
{
    /// <summary>Replaces the rows and selects <paramref name="select"/> (or the first row).</summary>
    void ShowRows(IReadOnlyList<ParkedOrderRow> rows, Guid? select);

    /// <summary>Redraws the summary line and the buttons from the presenter.</summary>
    void Render();
}

/// <summary>
/// Đơn đang chờ (F11) logic: list parked carts oldest first, resume one, discard one or all forgotten ones
/// (parked more than <see cref="ParkedOrderRules.StaleAfter"/> ago). A list that cannot be read says so in red and
/// leaves the POS badge alone, instead of an unhandled error or a badge reset to 0.
/// </summary>
public sealed class ParkedOrdersPresenter : Presenter<IParkedOrdersView>
{
    private readonly TimeProvider _clock;
    private IReadOnlyList<ParkedOrderRow> _rows = [];
    private TimeSpan _storeOffset;
    private bool _busy;
    private string? _loadError;

    public ParkedOrdersPresenter(IServiceScopeFactory scopeFactory, TimeProvider clock)
        : base(scopeFactory)
    {
        _clock = clock;
    }

    public bool CartBusy { get; private set; }

    public IReadOnlyList<ParkedOrderRow> Rows => _rows;

    /// <summary>The order to resume once the dialog closes with OK.</summary>
    public Guid? Chosen { get; private set; }

    /// <summary>Orders still parked after the last successful load; null when the list could not be read.</summary>
    public int? Remaining { get; private set; }

    public int StaleCount => _rows.Count(r => r.IsStale);

    public string Hint => CartBusy
        ? "Đơn đang bán sẽ được lưu tạm trước khi gọi lại đơn đã chọn."
        : "Chọn đơn để tiếp tục bán. Giá được cập nhật theo bảng giá hiện tại.";

    /// <summary>"3 đơn đang chờ · 1 đơn lưu quá 12 giờ (tô vàng)" – red when the list could not be read.</summary>
    public (string Text, Tone Tone) Summary
    {
        get
        {
            if (_loadError is { } error)
            {
                return ($"Không đọc được danh sách đơn chờ: {error}", Tone.Danger);
            }

            if (_rows.Count == 0)
            {
                return ("Không có đơn nào đang chờ.", Tone.Muted);
            }

            var head = $"{_rows.Count} đơn đang chờ";
            return StaleCount > 0
                ? ($"{head} · {StaleCount} đơn lưu quá {(int)ParkedOrderRules.StaleAfter.TotalHours} giờ (tô vàng) – có thể khách đã bỏ về", Tone.Warning)
                : (head, Tone.Muted);
        }
    }

    public string DiscardStaleText => $"Xóa đơn cũ ({StaleCount})";

    public bool CanDiscardStale => !_busy && StaleCount > 0;

    public bool IsBusy => _busy;

    public ParkedOrdersPresenter For(bool cartBusy, TimeSpan storeOffset)
    {
        CartBusy = cartBusy;
        _storeOffset = storeOffset;
        return this;
    }

    public bool CanUse(ParkedOrderRow? row) => !_busy && row is not null;

    public async Task LoadAsync(Guid? select = null)
    {
        IReadOnlyList<ParkedOrder> orders;
        try
        {
            orders = await UseAsync<IParkedOrderService, IReadOnlyList<ParkedOrder>>(s => s.ListAsync());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!ViewAlive)
            {
                return;
            }

            _loadError = ex.Message;
            _rows = [];
            View.ShowRows(_rows, null);
            View.Render();
            return;
        }

        if (!ViewAlive)
        {
            return;
        }

        var now = _clock.GetUtcNow();
        _loadError = null;
        _rows = orders.OrderBy(o => o.ParkedAt).Select(o => ParkedOrderRow.From(o, now, _storeOffset)).ToList();
        Remaining = _rows.Count;
        View.ShowRows(_rows, select is { } id && _rows.Any(r => r.Id == id) ? id : null);
        View.Render();
    }

    /// <summary>Enter / double-click / Gọi lại; true when the dialog should close with OK.</summary>
    public bool Resume(ParkedOrderRow? row)
    {
        if (!CanUse(row))
        {
            return false;
        }

        Chosen = row!.Id;
        return true;
    }

    /// <summary>Delete / Xóa đơn: asks (red), discards, reloads keeping the cursor on the next order.</summary>
    public async Task DiscardAsync(ParkedOrderRow? row)
    {
        if (!CanUse(row)
            || !View.Confirm(
                $"Xóa đơn lưu tạm \"{row!.Label}\" ({row.LineCount} mặt hàng)? Khách sẽ phải quét lại từ đầu.",
                "Xóa đơn lưu tạm",
                "Xóa đơn",
                danger: true))
        {
            return;
        }

        var next = NeighbourOf(row);
        await RunAsync(async () =>
        {
            var result = await UseAsync<IParkedOrderService, Result>(s => s.DiscardAsync(row.Id));
            if (result.IsFailure && ViewAlive)
            {
                View.ShowWarning(result.Error.Message, "Xóa đơn lưu tạm");
            }

            await LoadAsync(next);
        });
    }

    /// <summary>Xóa đơn cũ: discards every order parked more than 12 hours ago after one red confirmation.</summary>
    public async Task DiscardStaleAsync()
    {
        var stale = _rows.Where(r => r.IsStale).ToList();
        if (_busy || stale.Count == 0
            || !View.Confirm(
                $"Xóa {stale.Count} đơn lưu tạm quá {(int)ParkedOrderRules.StaleAfter.TotalHours} giờ ({string.Join(", ", stale.Select(r => $"\"{r.Label}\""))})? "
                + "Các đơn này không gọi lại được nữa.",
                "Xóa đơn cũ",
                "Xóa đơn cũ",
                danger: true))
        {
            return;
        }

        await RunAsync(async () =>
        {
            var removed = 0;
            var problems = new List<string>();
            foreach (var row in stale)
            {
                var result = await UseAsync<IParkedOrderService, Result>(s => s.DiscardAsync(row.Id));
                if (result.IsSuccess)
                {
                    removed++;
                }
                else if (result.Error.Code != "not_found")
                {
                    // Already resumed or removed elsewhere is what the cashier wanted anyway.
                    problems.Add($"\"{row.Label}\": {result.Error.Message}");
                }
            }

            if (!ViewAlive)
            {
                return;
            }

            if (removed > 0)
            {
                View.ToastSuccess($"Đã xóa {removed} đơn lưu tạm cũ.");
            }

            if (problems.Count > 0)
            {
                View.ShowWarning(string.Join("\n", problems), "Xóa đơn cũ");
            }

            await LoadAsync();
        });
    }

    private Guid? NeighbourOf(ParkedOrderRow row)
    {
        var index = _rows.ToList().FindIndex(r => r.Id == row.Id);
        if (index < 0)
        {
            return null;
        }

        return index + 1 < _rows.Count ? _rows[index + 1].Id : index > 0 ? _rows[index - 1].Id : null;
    }

    private async Task RunAsync(Func<Task> work)
    {
        _busy = true;
        View.Render();
        try
        {
            await work();
        }
        finally
        {
            _busy = false;
            if (ViewAlive)
            {
                View.Render();
            }
        }
    }
}
