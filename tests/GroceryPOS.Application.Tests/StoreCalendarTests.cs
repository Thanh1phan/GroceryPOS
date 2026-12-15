using GroceryPOS.Application.Common;

namespace GroceryPOS.Application.Tests;

public class StoreCalendarTests
{
    [Fact]
    public void A_day_picked_on_a_pc_in_another_time_zone_is_still_the_store_day()
    {
        var today = DateTime.Today; // Kind = Local
        var elsewhere = TimeZoneInfo.Local.GetUtcOffset(today) + TimeSpan.FromHours(1); // never the PC's own offset

        var start = StoreCalendar.StartOf(today.AddHours(15), elsewhere);

        Assert.Equal(elsewhere, start.Offset);
        Assert.Equal(DateOnly.FromDateTime(today), DateOnly.FromDateTime(start.DateTime));
        Assert.Equal(TimeSpan.Zero, start.TimeOfDay);
    }
}
