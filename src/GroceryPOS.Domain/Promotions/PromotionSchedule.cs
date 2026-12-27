using System.Globalization;
using GroceryPOS.Domain.Common;

namespace GroceryPOS.Domain.Promotions;

/// <summary>
/// When a promotion applies, in store-local time: from <see cref="StartDate"/> to <see cref="EndDate"/> (both days
/// included), optionally only on some days of the week and only between <see cref="StartTime"/> (included) and
/// <see cref="EndTime"/> (excluded) – e.g. "giờ vàng 17:00–19:00 thứ 7, CN". A window cannot cross midnight.
/// </summary>
public sealed record PromotionSchedule
{
    /// <summary>Longest a single promotion may run (about a year); longer ones are usually a mistyped year.</summary>
    public const int MaxDays = 366;

    private PromotionSchedule(DateOnly startDate, DateOnly endDate, PromotionDays days, TimeOnly? startTime, TimeOnly? endTime)
    {
        StartDate = startDate;
        EndDate = endDate;
        Days = days;
        StartTime = startTime;
        EndTime = endTime;
    }

    public DateOnly StartDate { get; }

    public DateOnly EndDate { get; }

    /// <summary><see cref="PromotionDays.Every"/> = every day.</summary>
    public PromotionDays Days { get; }

    public TimeOnly? StartTime { get; }

    public TimeOnly? EndTime { get; }

    public bool HasTimeWindow => StartTime is not null;

    public static PromotionSchedule Create(
        DateOnly startDate, DateOnly endDate, PromotionDays days = PromotionDays.Every, TimeOnly? startTime = null, TimeOnly? endTime = null)
    {
        if (endDate < startDate)
        {
            throw new DomainException("promotion.dates", "Ngày kết thúc phải sau hoặc bằng ngày bắt đầu.");
        }

        if (endDate.DayNumber - startDate.DayNumber + 1 > MaxDays)
        {
            throw new DomainException("promotion.dates", $"Một chương trình khuyến mãi chạy tối đa {MaxDays} ngày.");
        }

        if (((int)days & ~(int)PromotionDays.All) != 0)
        {
            throw new DomainException("promotion.days", "Ngày áp dụng trong tuần không hợp lệ.");
        }

        if (startTime.HasValue != endTime.HasValue)
        {
            throw new DomainException("promotion.hours", "Khung giờ cần cả giờ bắt đầu và giờ kết thúc.");
        }

        if (startTime is { } from && endTime is { } to)
        {
            from = Truncate(from);
            to = Truncate(to);
            if (to <= from)
            {
                throw new DomainException("promotion.hours", "Giờ kết thúc phải sau giờ bắt đầu (khung giờ không qua nửa đêm).");
            }

            startTime = from;
            endTime = to;
        }

        if (days == PromotionDays.All)
        {
            days = PromotionDays.Every;
        }

        if (days != PromotionDays.Every && !Enumerable.Range(0, endDate.DayNumber - startDate.DayNumber + 1)
                .Any(i => Includes(days, startDate.AddDays(i).DayOfWeek)))
        {
            throw new DomainException("promotion.days", "Không có ngày nào trong khoảng thời gian rơi vào các thứ đã chọn.");
        }

        return new PromotionSchedule(startDate, endDate, days, startTime, endTime);
    }

    /// <summary>True when the promotion applies at <paramref name="storeLocal"/> (store-local clock time).</summary>
    public bool Covers(DateTime storeLocal)
    {
        var date = DateOnly.FromDateTime(storeLocal);
        if (date < StartDate || date > EndDate || !Includes(Days, storeLocal.DayOfWeek))
        {
            return false;
        }

        if (StartTime is { } from && EndTime is { } to)
        {
            var time = TimeOnly.FromDateTime(storeLocal);
            return time >= from && time < to;
        }

        return true;
    }

    /// <summary>True when the promotion's dates include <paramref name="date"/> (days and hours not checked).</summary>
    public bool IncludesDate(DateOnly date) => date >= StartDate && date <= EndDate;

    public static bool Includes(PromotionDays days, DayOfWeek day) =>
        days == PromotionDays.Every || (days & Flag(day)) != 0;

    public static PromotionDays Flag(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => PromotionDays.Monday,
        DayOfWeek.Tuesday => PromotionDays.Tuesday,
        DayOfWeek.Wednesday => PromotionDays.Wednesday,
        DayOfWeek.Thursday => PromotionDays.Thursday,
        DayOfWeek.Friday => PromotionDays.Friday,
        DayOfWeek.Saturday => PromotionDays.Saturday,
        _ => PromotionDays.Sunday,
    };

    /// <summary>"25/12/2026 – 31/12/2026 · T7, CN · 17:00–19:00".</summary>
    public string Describe() => Describe(StartDate, EndDate, Days, StartTime, EndTime);

    /// <summary>Same text as <see cref="Describe()"/> for stored values, without validating them.</summary>
    public static string Describe(DateOnly startDate, DateOnly endDate, PromotionDays days, TimeOnly? startTime, TimeOnly? endTime)
    {
        var text = startDate == endDate
            ? Date(startDate)
            : $"{Date(startDate)} – {Date(endDate)}";
        if (days is not (PromotionDays.Every or PromotionDays.All))
        {
            text += " · " + DescribeDays(days);
        }

        if (startTime is { } from && endTime is { } to)
        {
            text += $" · {from.ToString("HH:mm", CultureInfo.InvariantCulture)}–{to.ToString("HH:mm", CultureInfo.InvariantCulture)}";
        }

        return text;
    }

    /// <summary>"T2, T4, CN".</summary>
    public static string DescribeDays(PromotionDays days)
    {
        if (days is PromotionDays.Every or PromotionDays.All)
        {
            return "Mọi ngày";
        }

        var names = new List<string>();
        foreach (var (flag, name) in new[]
                 {
                     (PromotionDays.Monday, "T2"), (PromotionDays.Tuesday, "T3"), (PromotionDays.Wednesday, "T4"),
                     (PromotionDays.Thursday, "T5"), (PromotionDays.Friday, "T6"), (PromotionDays.Saturday, "T7"),
                     (PromotionDays.Sunday, "CN"),
                 })
        {
            if ((days & flag) != 0)
            {
                names.Add(name);
            }
        }

        return string.Join(", ", names);
    }

    private static string Date(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static TimeOnly Truncate(TimeOnly time) => new(time.Hour, time.Minute);
}
