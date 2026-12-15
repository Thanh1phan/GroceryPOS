using System.Globalization;
using GroceryPOS.Application.Catalog;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Sales;
using GroceryPOS.Presentation.Mvp;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Presentation.Catalog;

/// <summary>The Lịch sử giá window as seen by its presenter.</summary>
public interface IPriceHistoryView : IView
{
    /// <summary>Redraws period, dates, KPI cards, status line and rows from the presenter.</summary>
    void Render();
}

/// <summary>Quick periods of the Lịch sử giá window; <see cref="Custom"/> once a date is typed.</summary>
public enum PriceHistoryPeriod
{
    All,
    Last30Days,
    Last90Days,
    ThisYear,
    Custom,
}

/// <summary>One price change as the grid shows it (store-local time, changes already worded).</summary>
public sealed record PriceHistoryRow(
    DateTime ChangedAt,
    decimal OldCostPrice,
    decimal NewCostPrice,
    string CostChange,
    decimal OldSellPrice,
    decimal NewSellPrice,
    string SellChange,
    string Margin,
    Tone MarginTone,
    string ChangedBy,
    string Source,
    string? Note);

/// <summary>A KPI card: value, note under it and accent.</summary>
public sealed record PriceHistoryStat(string Value, string Note, Tone Tone);

/// <summary>
/// Lịch sử giá of one product: every cost / selling price change (manual edits and goods receipts) in a period,
/// with the change of each price in ₫ and %, the margin left after each change, and KPI cards for the current
/// prices and how they moved over the period. Only the newest load is shown; failures are worded on the status line.
/// </summary>
public sealed class PriceHistoryPresenter : Presenter<IPriceHistoryView>
{
    public static readonly IReadOnlyList<string> PeriodNames = ["Tất cả", "30 ngày", "90 ngày", "Năm nay", "Tùy chọn"];

    public const string RangeError = "Đến ngày phải từ ngày bắt đầu trở đi.";

    private readonly TimeProvider _clock;
    private TimeSpan _storeOffset = SalesOptions.Default.StoreUtcOffset;
    private bool _offsetRead;
    private int _sequence;
    private ProductListItem? _product;
    private IReadOnlyList<PriceHistoryEntry> _entries = [];
    private string? _problem;

    public PriceHistoryPresenter(IServiceScopeFactory scopeFactory, TimeProvider clock)
        : base(scopeFactory)
    {
        _clock = clock;
    }

    public PriceHistoryPeriod Period { get; private set; } = PriceHistoryPeriod.All;

    /// <summary>First day shown (store-local date); null = from the beginning.</summary>
    public DateTime? From { get; private set; }

    /// <summary>Last day shown, inclusive; null = up to now.</summary>
    public DateTime? To { get; private set; }

    /// <summary>Set when the dates cannot be used (shown under "Đến ngày"); nothing is loaded then.</summary>
    public string? DateError { get; private set; }

    public bool IsLoading { get; private set; }

    public bool HasLoaded { get; private set; }

    public string Title => _product is null ? "Lịch sử giá" : $"Lịch sử giá – {_product.Name}";

    public string Heading => _product is null ? "Lịch sử giá" : $"{_product.Code} – {_product.Name} ({_product.Unit})";

    public IReadOnlyList<PriceHistoryRow> Rows { get; private set; } = [];

    public PriceHistoryPresenter For(ProductListItem product)
    {
        _product = product ?? throw new ArgumentNullException(nameof(product));
        return this;
    }

    private ProductListItem Product => _product ?? throw new InvalidOperationException("Call For(product) first.");

    /// <summary>Picks a quick period and reloads; <see cref="PriceHistoryPeriod.Custom"/> keeps the typed dates.</summary>
    public Task SelectPeriodAsync(PriceHistoryPeriod period)
    {
        Period = period;
        var today = Today();
        (From, To) = period switch
        {
            PriceHistoryPeriod.Last30Days => (today.AddDays(-29), today),
            PriceHistoryPeriod.Last90Days => (today.AddDays(-89), today),
            PriceHistoryPeriod.ThisYear => (new DateTime(today.Year, 1, 1), today),
            PriceHistoryPeriod.Custom => (From ?? today.AddDays(-29), To ?? today),
            _ => ((DateTime?)null, (DateTime?)null),
        };
        return LoadAsync();
    }

    /// <summary>Dates typed by the user: switches to <see cref="PriceHistoryPeriod.Custom"/> (or "Tất cả" when both are cleared).</summary>
    public Task SetRangeAsync(DateTime? from, DateTime? to)
    {
        From = from?.Date;
        To = to?.Date;
        Period = From is null && To is null ? PriceHistoryPeriod.All : PriceHistoryPeriod.Custom;
        return LoadAsync();
    }

    /// <summary>Loads the changes of the current period; a load started later wins over a slower earlier one.</summary>
    public async Task LoadAsync()
    {
        DateError = From is { } f && To is { } t && t < f ? RangeError : null;
        if (DateError is not null)
        {
            Render();
            return;
        }

        var ticket = ++_sequence;
        IsLoading = true;
        Render();
        Result<IReadOnlyList<PriceHistoryEntry>> result;
        try
        {
            result = await UseScopeAsync(async sp =>
            {
                if (!_offsetRead)
                {
                    _storeOffset = (sp.GetService<SalesOptions>() ?? SalesOptions.Default).StoreUtcOffset;
                    _offsetRead = true;
                }

                var from = From is { } day ? StoreCalendar.StartOf(day, _storeOffset) : (DateTimeOffset?)null;
                var to = To is { } last ? StoreCalendar.StartOf(last.AddDays(1), _storeOffset) : (DateTimeOffset?)null;
                return await sp.GetRequiredService<IPriceHistoryService>().ListByProductAsync(Product.Id, from, to);
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result = Result.Failure<IReadOnlyList<PriceHistoryEntry>>(Error.Validation($"Không tải được lịch sử giá: {ex.Message}"));
        }

        if (ticket != _sequence || !ViewAlive)
        {
            return;
        }

        IsLoading = false;
        HasLoaded = true;
        if (result.IsSuccess)
        {
            _problem = null;
            _entries = result.Value.OrderByDescending(e => e.ChangedAt).ThenByDescending(e => e.Id).ToList();
        }
        else
        {
            _problem = result.Error.Message;
            _entries = [];
        }

        Rows = _entries.Select(ToRow).ToList();
        Render();
    }

    /// <summary>Status line under the cards: the latest change, an empty period, or why nothing could be loaded.</summary>
    public (string Text, Tone Tone) Status
    {
        get
        {
            if (DateError is not null)
            {
                return (DateError, Tone.Danger);
            }

            if (_problem is not null)
            {
                return (_problem, Tone.Danger);
            }

            if (!HasLoaded)
            {
                return ("Đang tải…", Tone.Muted);
            }

            if (_entries.Count == 0)
            {
                return (Period == PriceHistoryPeriod.All
                    ? "Chưa có thay đổi giá nào."
                    : "Không có thay đổi giá nào trong khoảng thời gian này.", Tone.Muted);
            }

            var latest = _entries[0];
            var by = latest.ChangedByUsername is { Length: > 0 } user ? $" bởi {user}" : string.Empty;
            return ($"Lần đổi gần nhất: {Local(latest.ChangedAt).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)}{by} ({latest.SourceName}).", Tone.Muted);
        }
    }

    /// <summary>"Số lần đổi giá": changes in the period, split by which price moved.</summary>
    public PriceHistoryStat Count
    {
        get
        {
            var sell = _entries.Count(e => e.OldSellPrice != e.NewSellPrice);
            var cost = _entries.Count(e => e.OldCostPrice != e.NewCostPrice);
            return new PriceHistoryStat(
                _entries.Count.ToString("#,0", Vnd.Culture),
                _entries.Count == 0 ? "trong kỳ" : $"giá bán {sell} · giá vốn {cost}",
                Tone.Normal);
        }
    }

    /// <summary>Current selling price and how it moved from the start of the period.</summary>
    public PriceHistoryStat SellPrice => Moved(Product.SellPrice, e => e.OldSellPrice, e => e.NewSellPrice, e => e.OldSellPrice != e.NewSellPrice);

    /// <summary>Current cost price and how it moved from the start of the period.</summary>
    public PriceHistoryStat CostPrice => Moved(Product.CostPrice, e => e.OldCostPrice, e => e.NewCostPrice, e => e.OldCostPrice != e.NewCostPrice);

    /// <summary>Margin at today's prices (red at a loss, amber when thin).</summary>
    public PriceHistoryStat Margin
    {
        get
        {
            var margin = PriceMargin.Of(Product.CostPrice, Product.SellPrice);
            var value = margin.PercentOfSellPrice is { } p ? Percent(p) : "–";
            var note = margin.PercentOfSellPrice is null ? "chưa đủ giá để tính" : $"{Vnd.Format(margin.Amount)} mỗi {Product.Unit}";
            return new PriceHistoryStat(value, note, ToneOf(margin.Tone));
        }
    }

    /// <summary>"+500 ₫ (+6,7 %)", "−500 ₫ (−6,3 %)", "–" when unchanged, "mới" when there was no price before.</summary>
    public static string Change(decimal oldPrice, decimal newPrice)
    {
        if (oldPrice == newPrice)
        {
            return "–";
        }

        if (oldPrice <= 0)
        {
            return "mới";
        }

        var diff = newPrice - oldPrice;
        return $"{Signed(diff)} ({SignedPercent(diff / oldPrice * 100m)})";
    }

    private PriceHistoryStat Moved(
        decimal current,
        Func<PriceHistoryEntry, decimal> oldOf,
        Func<PriceHistoryEntry, decimal> newOf,
        Func<PriceHistoryEntry, bool> changed)
    {
        var moves = _entries.Where(changed).ToList();
        if (moves.Count == 0)
        {
            return new PriceHistoryStat(Vnd.Format(current), "không đổi trong kỳ", Tone.Muted);
        }

        // _entries is newest first: the start of the period is the old price of the earliest change.
        var start = oldOf(moves[^1]);
        var end = newOf(moves[0]);
        if (start == end)
        {
            return new PriceHistoryStat(Vnd.Format(current), $"đổi {moves.Count} lần, về lại {Vnd.Format(start)}", Tone.Muted);
        }

        var tone = end > start ? Tone.Warning : Tone.Success;
        return new PriceHistoryStat(Vnd.Format(current), $"từ {Vnd.Format(start)} · {Change(start, end)}", tone);
    }

    private PriceHistoryRow ToRow(PriceHistoryEntry e)
    {
        var margin = PriceMargin.Of(e.NewCostPrice, e.NewSellPrice);
        return new PriceHistoryRow(
            Local(e.ChangedAt),
            e.OldCostPrice,
            e.NewCostPrice,
            Change(e.OldCostPrice, e.NewCostPrice),
            e.OldSellPrice,
            e.NewSellPrice,
            Change(e.OldSellPrice, e.NewSellPrice),
            margin.PercentOfSellPrice is { } p ? Percent(p) : "–",
            ToneOf(margin.Tone),
            e.ChangedByUsername is { Length: > 0 } user ? user : "hệ thống",
            e.SourceName,
            e.Note);
    }

    private static Tone ToneOf(PriceMarginTone tone) => tone switch
    {
        PriceMarginTone.Loss => Tone.Danger,
        PriceMarginTone.Thin => Tone.Warning,
        PriceMarginTone.Good => Tone.Normal,
        _ => Tone.Muted,
    };

    private DateTime Local(DateTimeOffset at) => at.ToOffset(_storeOffset).DateTime;

    private DateTime Today() => _clock.GetUtcNow().ToOffset(_storeOffset).Date;

    private static string Signed(decimal amount) => amount > 0 ? "+" + Vnd.Format(amount) : "−" + Vnd.Format(-amount);

    private static string SignedPercent(decimal percent) => (percent > 0 ? "+" : "−") + Percent(Math.Abs(percent));

    private static string Percent(decimal percent) =>
        Math.Round(percent, 1, MidpointRounding.AwayFromZero).ToString("0.0", Vnd.Culture) + " %";

    private void Render()
    {
        if (ViewAlive)
        {
            View.Render();
        }
    }
}
