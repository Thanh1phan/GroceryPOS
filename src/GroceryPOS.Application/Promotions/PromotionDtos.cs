using GroceryPOS.Domain.Promotions;

namespace GroceryPOS.Application.Promotions;

/// <summary>One product line of a promotion as typed on the edit dialog (quantities and prices in the base unit).</summary>
public sealed record PromotionItemInput(int ProductId, PromotionItemRole Role, int Quantity = 1, decimal? Price = null);

/// <summary>Create/update a promotion. The type cannot change on update.</summary>
public sealed record SavePromotionRequest(
    string Name,
    PromotionType Type,
    DateOnly StartDate,
    DateOnly EndDate,
    IReadOnlyList<PromotionItemInput> Items,
    decimal? ComboPrice = null,
    PromotionDays Days = PromotionDays.Every,
    TimeOnly? StartTime = null,
    TimeOnly? EndTime = null,
    string? Note = null);

/// <summary>A row of the Khuyến mãi list.</summary>
public sealed record PromotionDto(
    int Id,
    string Code,
    string Name,
    PromotionType Type,
    DateOnly StartDate,
    DateOnly EndDate,
    PromotionDays Days,
    TimeOnly? StartTime,
    TimeOnly? EndTime,
    PromotionStatus Status,
    int ProductCount,
    string Summary,
    DateTimeOffset? StoppedAt,
    string? StoppedBy)
{
    public string TypeName => PromotionText.TypeName(Type);

    public string StatusName => PromotionText.StatusName(Status);

    public string ScheduleText => PromotionSchedule.Describe(StartDate, EndDate, Days, StartTime, EndTime);
}

/// <summary>One product of a promotion with its current catalogue data.</summary>
public sealed record PromotionItemDto(
    int ProductId,
    string ProductCode,
    string ProductName,
    string Unit,
    PromotionItemRole Role,
    int Quantity,
    decimal? Price,
    decimal RegularPrice,
    decimal CostPrice,
    bool ProductActive)
{
    /// <summary>The promotional price sells at or below cost (shown in red on the dialog).</summary>
    public bool BelowCost => Price is { } price && CostPrice > 0 && price <= CostPrice;
}

/// <summary>Everything the edit dialog shows.</summary>
public sealed record PromotionDetailDto(
    PromotionDto Promotion,
    IReadOnlyList<PromotionItemDto> Items,
    decimal? ComboPrice,
    string? Note)
{
    /// <summary>Regular price of one combo at today's prices (quantity × selling price of each part).</summary>
    public decimal RegularComboValue => Items.Where(i => i.Role == PromotionItemRole.ComboPart).Sum(i => i.Quantity * i.RegularPrice);
}
