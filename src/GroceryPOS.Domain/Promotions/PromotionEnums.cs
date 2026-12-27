namespace GroceryPOS.Domain.Promotions;

/// <summary>The kinds of promotion (khuyến mãi) the store runs.</summary>
public enum PromotionType
{
    /// <summary>Giá khuyến mãi: one or more products sold at a lower price per base unit for a while.</summary>
    SpecialPrice = 1,

    /// <summary>Mua X tặng Y: buying X of a product gives Y of the same or another product free.</summary>
    BuyXGetY = 2,

    /// <summary>Giá combo: a set of products (e.g. 1 mì + 1 trứng, or 3 gói) sold together at one price.</summary>
    ComboPrice = 3,
}

/// <summary>Where a promotion stands at a given moment.</summary>
public enum PromotionStatus
{
    /// <summary>Sắp diễn ra: its first day has not come yet.</summary>
    Upcoming = 0,

    /// <summary>Đang chạy: today is within its dates (it may still be outside its days or hours right now).</summary>
    Running = 1,

    /// <summary>Đã hết: its last day is over.</summary>
    Ended = 2,

    /// <summary>Đã dừng: stopped early by a manager.</summary>
    Stopped = 3,
}

/// <summary>Days of the week a promotion applies on. <see cref="Every"/> (no day picked) means every day.</summary>
[Flags]
public enum PromotionDays
{
    Every = 0,
    Monday = 1,
    Tuesday = 2,
    Wednesday = 4,
    Thursday = 8,
    Friday = 16,
    Saturday = 32,
    Sunday = 64,
    All = Monday | Tuesday | Wednesday | Thursday | Friday | Saturday | Sunday,
}

/// <summary>What a product does in a promotion.</summary>
public enum PromotionItemRole
{
    /// <summary>Sold at <see cref="PromotionItem.Price"/> per base unit (giá khuyến mãi).</summary>
    Discounted = 1,

    /// <summary>The product to buy, <see cref="PromotionItem.Quantity"/> = X (mua X).</summary>
    Buy = 2,

    /// <summary>The product given free, <see cref="PromotionItem.Quantity"/> = Y (tặng Y).</summary>
    Gift = 3,

    /// <summary>One part of a combo, <see cref="PromotionItem.Quantity"/> base units per combo.</summary>
    ComboPart = 4,
}

public static class PromotionText
{
    public static string TypeName(PromotionType type) => type switch
    {
        PromotionType.SpecialPrice => "Giá khuyến mãi",
        PromotionType.BuyXGetY => "Mua X tặng Y",
        PromotionType.ComboPrice => "Giá combo",
        _ => type.ToString(),
    };

    public static string StatusName(PromotionStatus status) => status switch
    {
        PromotionStatus.Upcoming => "Sắp diễn ra",
        PromotionStatus.Running => "Đang chạy",
        PromotionStatus.Ended => "Đã hết",
        PromotionStatus.Stopped => "Đã dừng",
        _ => status.ToString(),
    };
}
