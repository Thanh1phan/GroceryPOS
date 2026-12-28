using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Promotions;
using GroceryPOS.Application.Sales;
using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Promotions;
using GroceryPOS.Presentation.Mvp;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Presentation.Promotions;

/// <summary>Status filter of the Khuyến mãi list.</summary>
public enum PromotionFilter
{
    All,
    Running,
    Upcoming,

    /// <summary>Đã hết or đã dừng.</summary>
    Finished,
}

public sealed record PromotionFilterOption(PromotionFilter Filter, string Name)
{
    public static IReadOnlyList<PromotionFilterOption> All { get; } =
    [
        new(PromotionFilter.All, "Tất cả"),
        new(PromotionFilter.Running, "Đang chạy"),
        new(PromotionFilter.Upcoming, "Sắp diễn ra"),
        new(PromotionFilter.Finished, "Đã hết / đã dừng"),
    ];
}

/// <summary>What the Khuyến mãi screen asks the edit dialog to open.</summary>
/// <param name="Type">Type of the promotion (fixed once created).</param>
/// <param name="Detail">The saved promotion; null for a new one.</param>
/// <param name="Copy">True: a new promotion pre-filled from <paramref name="Detail"/> (Sao chép).</param>
public sealed record PromotionEditorRequest(PromotionType Type, PromotionDetailDto? Detail = null, bool Copy = false);

/// <summary>A row of the Khuyến mãi list with its status as the store sees it right now.</summary>
public sealed record PromotionRow(PromotionDto Promotion, string StatusText, Tone StatusTone, bool AppliesNow)
{
    public int Id => Promotion.Id;

    public string Code => Promotion.Code;

    public string Name => Promotion.Name;

    public string TypeName => Promotion.TypeName;

    public string ScheduleText => Promotion.ScheduleText;

    public string Summary => Promotion.Summary;

    public int ProductCount => Promotion.ProductCount;

    public PromotionStatus Status => Promotion.Status;

    /// <summary>Upcoming and running promotions can be stopped (an upcoming one is cancelled).</summary>
    public bool CanStop => Status is PromotionStatus.Upcoming or PromotionStatus.Running;

    public bool Matches(PromotionFilter filter) => filter switch
    {
        PromotionFilter.Running => Status == PromotionStatus.Running,
        PromotionFilter.Upcoming => Status == PromotionStatus.Upcoming,
        PromotionFilter.Finished => Status is PromotionStatus.Ended or PromotionStatus.Stopped,
        _ => true,
    };

    /// <summary>
    /// "Đang chạy" (green) when the promotion applies at <paramref name="now"/>; "Đang chạy · ngoài khung giờ" or
    /// "Đang chạy · nghỉ hôm nay" when today is within its dates but not its hours or weekdays;
    /// "Sắp diễn ra · từ ngày mai" / "· còn 5 ngày"; "Đã hết"; "Đã dừng · admin".
    /// </summary>
    public static PromotionRow From(PromotionDto promotion, DateTimeOffset now, TimeSpan storeOffset)
    {
        ArgumentNullException.ThrowIfNull(promotion);
        var local = now.ToOffset(storeOffset).DateTime;
        var today = DateOnly.FromDateTime(local);
        switch (promotion.Status)
        {
            case PromotionStatus.Running:
                var schedule = TrySchedule(promotion);
                if (schedule is null || schedule.Covers(local))
                {
                    return new(promotion, "Đang chạy", Tone.Success, schedule is not null);
                }

                return PromotionSchedule.Includes(schedule.Days, local.DayOfWeek)
                    ? new(promotion, "Đang chạy · ngoài khung giờ", Tone.Normal, false)
                    : new(promotion, "Đang chạy · nghỉ hôm nay", Tone.Normal, false);
            case PromotionStatus.Upcoming:
                var days = promotion.StartDate.DayNumber - today.DayNumber;
                return new(promotion, days <= 1 ? "Sắp diễn ra · từ ngày mai" : $"Sắp diễn ra · còn {days} ngày", Tone.Info, false);
            case PromotionStatus.Stopped:
                return new(promotion, string.IsNullOrWhiteSpace(promotion.StoppedBy) ? "Đã dừng" : $"Đã dừng · {promotion.StoppedBy}", Tone.Muted, false);
            default:
                return new(promotion, "Đã hết", Tone.Muted, false);
        }
    }

    private static PromotionSchedule? TrySchedule(PromotionDto promotion)
    {
        try
        {
            return PromotionSchedule.Create(promotion.StartDate, promotion.EndDate, promotion.Days, promotion.StartTime, promotion.EndTime);
        }
        catch (DomainException)
        {
            return null;
        }
    }
}

/// <summary>The Khuyến mãi screen as seen by its presenter.</summary>
public interface IPromotionListView : IView
{
    /// <summary>Asks which kind of promotion to create; null when the user backed out.</summary>
    PromotionType? ChooseType();

    /// <summary>Opens the edit dialog; true when it was saved.</summary>
    bool OpenEditor(PromotionEditorRequest request);

    /// <summary>Reloads the list (keeps the selection by key).</summary>
    Task ReloadAsync();

    /// <summary>The line above the list: "2 đang chạy · 1 sắp diễn ra · 4 đã hết hoặc đã dừng".</summary>
    void ShowCounts(string text);
}

/// <summary>
/// Khuyến mãi screen logic: list with live status and filter, create (choosing the type first), edit or view,
/// copy an old promotion into a new one, and stop early (an upcoming one is cancelled) with a confirmation.
/// Viewing needs <c>products.view</c> (the service checks it); every change needs <c>promotions.manage</c>.
/// </summary>
public sealed class PromotionListPresenter : Presenter<IPromotionListView>
{
    public const string Title = "Khuyến mãi";
    private const string DeniedText = "Bạn không có quyền quản lý khuyến mãi.";

    private readonly TimeProvider _clock;
    private IReadOnlyList<PromotionRow> _rows = [];
    private int _loadVersion;

    public PromotionListPresenter(IServiceScopeFactory scopeFactory, ICurrentUser currentUser, TimeProvider clock)
        : base(scopeFactory)
    {
        ArgumentNullException.ThrowIfNull(currentUser);
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        CanManage = currentUser.HasPermission(Permissions.PromotionsManage);
    }

    /// <summary>Tạo, Sửa, Sao chép and Dừng need <c>promotions.manage</c>.</summary>
    public bool CanManage { get; }

    /// <summary>The status filter; set by the view before reloading.</summary>
    public PromotionFilter Filter { get; set; } = PromotionFilter.All;

    /// <summary>Caption of the open button for the selected row: "Sửa" when it can still change, otherwise "Xem".</summary>
    public string OpenText(PromotionRow? row) => CanManage && row is not { Status: PromotionStatus.Stopped } ? "Sửa" : "Xem";

    /// <summary>Caption of the stop button: an upcoming promotion is cancelled, a running one stopped.</summary>
    public static string StopText(PromotionRow? row) => row is { Status: PromotionStatus.Upcoming } ? "Hủy chương trình" : "Dừng khuyến mãi";

    public static string CountsText(IReadOnlyList<PromotionRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            return "Chưa có chương trình khuyến mãi nào. Bấm \"Tạo khuyến mãi\" để bắt đầu.";
        }

        var running = rows.Count(r => r.Status == PromotionStatus.Running);
        var now = rows.Count(r => r.AppliesNow);
        var upcoming = rows.Count(r => r.Status == PromotionStatus.Upcoming);
        var finished = rows.Count - running - upcoming;
        var parts = new List<string>
        {
            running == now || running == 0 ? $"{running} đang chạy" : $"{running} đang chạy ({now} đang áp dụng lúc này)",
            $"{upcoming} sắp diễn ra",
            $"{finished} đã hết hoặc đã dừng",
        };
        return string.Join(" · ", parts);
    }

    /// <summary>The rows matching <see cref="Filter"/>, or null after showing the error (the view keeps what it had).</summary>
    public async Task<IReadOnlyList<PromotionRow>?> LoadAsync(CancellationToken cancellationToken = default)
    {
        var version = ++_loadVersion;
        var (result, offset) = await UseScopeAsync(async sp =>
        {
            var storeOffset = (sp.GetService<SalesOptions>() ?? SalesOptions.Default).StoreUtcOffset;
            return (await sp.GetRequiredService<IPromotionService>().ListAsync(cancellationToken), storeOffset);
        });
        if (version != _loadVersion || !ViewAlive)
        {
            return null;
        }

        if (result.IsFailure)
        {
            View.ToastError(result.Error.Message, Title);
            return null;
        }

        var now = _clock.GetUtcNow();
        _rows = result.Value.Select(p => PromotionRow.From(p, now, offset)).ToList();
        View.ShowCounts(CountsText(_rows));
        return Filtered();
    }

    /// <summary>The last loaded rows under the current <see cref="Filter"/> (no reload).</summary>
    public IReadOnlyList<PromotionRow> Filtered() => _rows.Where(r => r.Matches(Filter)).ToList();

    public async Task AddAsync()
    {
        if (!CanManage)
        {
            View.ShowWarning(DeniedText, Title);
            return;
        }

        if (View.ChooseType() is not { } type || !ViewAlive)
        {
            return;
        }

        if (View.OpenEditor(new PromotionEditorRequest(type)) && ViewAlive)
        {
            View.ToastSuccess($"Đã tạo chương trình {PromotionText.TypeName(type).ToLowerInvariant()}.");
            await View.ReloadAsync();
        }
    }

    /// <summary>Opens the selected promotion: editable with <c>promotions.manage</c> unless stopped, otherwise read-only.</summary>
    public async Task OpenAsync(PromotionRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var detail = await LoadDetailAsync(row);
        if (detail is null)
        {
            return;
        }

        if (View.OpenEditor(new PromotionEditorRequest(detail.Promotion.Type, detail)) && ViewAlive)
        {
            View.ToastSuccess($"Đã lưu khuyến mãi {row.Code}.");
            await View.ReloadAsync();
        }
    }

    /// <summary>Starts a new promotion from the selected one (same type, products and prices; new dates).</summary>
    public async Task CopyAsync(PromotionRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!CanManage)
        {
            View.ShowWarning(DeniedText, Title);
            return;
        }

        var detail = await LoadDetailAsync(row);
        if (detail is null)
        {
            return;
        }

        if (View.OpenEditor(new PromotionEditorRequest(detail.Promotion.Type, detail, Copy: true)) && ViewAlive)
        {
            View.ToastSuccess($"Đã tạo chương trình mới từ {row.Code}.");
            await View.ReloadAsync();
        }
    }

    /// <summary>Stops a running promotion now, or cancels an upcoming one, after asking.</summary>
    public async Task StopAsync(PromotionRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!CanManage)
        {
            View.ShowWarning(DeniedText, Title);
            return;
        }

        if (!row.CanStop)
        {
            View.ShowWarning($"Khuyến mãi {row.Code} đã {(row.Status == PromotionStatus.Stopped ? "dừng" : "kết thúc")}, không cần dừng nữa.", Title);
            return;
        }

        var upcoming = row.Status == PromotionStatus.Upcoming;
        var question = upcoming
            ? $"Hủy chương trình {row.Code} – {row.Name}?\nChương trình chưa bắt đầu nên sẽ không áp dụng ngày nào. Không mở lại được; muốn chạy lại hãy dùng \"Sao chép\"."
            : $"Dừng ngay khuyến mãi {row.Code} – {row.Name}?\nTừ bây giờ quầy thu ngân bán theo giá thường; các hóa đơn đã bán vẫn giữ giá khuyến mãi. Không mở lại được; muốn chạy lại hãy dùng \"Sao chép\".";
        if (!View.Confirm(question, Title, StopText(row), danger: true))
        {
            return;
        }

        var result = await UseAsync<IPromotionService, Result<PromotionDto>>(s => s.StopAsync(row.Id));
        if (!ViewAlive)
        {
            return;
        }

        if (result.IsFailure)
        {
            View.ShowWarning(result.Error.Message, Title);
        }
        else
        {
            View.ToastSuccess(upcoming ? $"Đã hủy chương trình {row.Code}." : $"Đã dừng khuyến mãi {row.Code}.");
        }

        await View.ReloadAsync(); // also after a failure: someone else may have stopped or changed it
    }

    private async Task<PromotionDetailDto?> LoadDetailAsync(PromotionRow row)
    {
        var result = await UseAsync<IPromotionService, Result<PromotionDetailDto>>(s => s.GetAsync(row.Id));
        if (!ViewAlive)
        {
            return null;
        }

        if (result.IsSuccess)
        {
            return result.Value;
        }

        View.ShowWarning(result.Error.Message, Title);
        if (result.Error.Code == "not_found")
        {
            await View.ReloadAsync();
        }

        return null;
    }
}
