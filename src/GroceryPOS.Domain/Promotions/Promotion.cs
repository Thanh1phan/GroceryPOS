using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Domain.Promotions;

/// <summary>What <see cref="Promotion"/> needs to know about one product of the promotion.</summary>
public sealed record PromotionItemSpec(int ProductId, PromotionItemRole Role, int Quantity = 1, decimal? Price = null)
{
    public static PromotionItemSpec Discounted(int productId, decimal price) => new(productId, PromotionItemRole.Discounted, 1, price);

    public static PromotionItemSpec Buy(int productId, int quantity) => new(productId, PromotionItemRole.Buy, quantity);

    public static PromotionItemSpec Gift(int productId, int quantity) => new(productId, PromotionItemRole.Gift, quantity);

    public static PromotionItemSpec ComboPart(int productId, int quantity) => new(productId, PromotionItemRole.ComboPart, quantity);
}

/// <summary>One product of a promotion. Quantities and prices are in the product's base unit (lon, gói, kg…).</summary>
public sealed class PromotionItem : Entity
{
    private PromotionItem()
    {
    }

    internal PromotionItem(PromotionItemSpec spec)
    {
        ProductId = spec.ProductId;
        Role = spec.Role;
        Quantity = spec.Quantity;
        Price = spec.Price;
    }

    public int PromotionId { get; private set; }

    public int ProductId { get; private set; }

    public PromotionItemRole Role { get; private set; }

    /// <summary>X for <see cref="PromotionItemRole.Buy"/>, Y for <see cref="PromotionItemRole.Gift"/>, units per combo for a combo part; 1 otherwise.</summary>
    public int Quantity { get; private set; }

    /// <summary>Promotional price per base unit (VAT included), only for <see cref="PromotionItemRole.Discounted"/>.</summary>
    public decimal? Price { get; private set; }

    public PromotionItemSpec ToSpec() => new(ProductId, Role, Quantity, Price);
}

/// <summary>
/// A promotion (chương trình khuyến mãi): a time-limited price, "mua X tặng Y" or a combo price, valid on the days
/// and hours of its <see cref="Schedule"/>. The type never changes after creation; a stopped promotion is read-only.
/// At the till the <see cref="PromotionEngine"/> picks the best promotion for each line (see <see cref="ToRule"/>).
/// </summary>
public sealed class Promotion : AuditableEntity
{
    public const int NameMaxLength = 100;
    public const int MaxItems = 200;
    public const int MaxQuantity = 1_000;

    private readonly List<PromotionItem> _items = new();

    private Promotion()
    {
        Schedule = null!;
    }

    public Promotion(string code, string name, PromotionType type, PromotionSchedule schedule,
        IEnumerable<PromotionItemSpec> items, decimal? comboPrice = null, string? note = null)
    {
        Code = Guard.NotEmpty(code, "promotion.code", "Mã khuyến mãi không được để trống", 32).ToUpperInvariant();
        if (!Enum.IsDefined(type))
        {
            throw new DomainException("promotion.type", "Loại khuyến mãi không hợp lệ.");
        }

        Type = type;
        Schedule = null!;
        Apply(name, schedule, items, comboPrice, note);
    }

    public string Code { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    public PromotionType Type { get; private set; }

    public PromotionSchedule Schedule { get; private set; }

    /// <summary>Price of one whole combo (VAT included), only for <see cref="PromotionType.ComboPrice"/>.</summary>
    public decimal? ComboPrice { get; private set; }

    public string? Note { get; private set; }

    /// <summary>When a manager stopped the promotion early (null while it runs on schedule).</summary>
    public DateTimeOffset? StoppedAt { get; private set; }

    public string? StoppedBy { get; private set; }

    public IReadOnlyList<PromotionItem> Items => _items;

    public bool IsStopped => StoppedAt is not null;

    /// <summary>Changes everything but the code and the type. A stopped promotion cannot be changed.</summary>
    public void Update(string name, PromotionSchedule schedule, IEnumerable<PromotionItemSpec> items, decimal? comboPrice = null, string? note = null)
    {
        if (IsStopped)
        {
            throw new DomainException("promotion.stopped", $"Khuyến mãi {Code} đã dừng, không sửa được nữa.");
        }

        Apply(name, schedule, items, comboPrice, note);
    }

    /// <summary>
    /// Ends the promotion now (dừng sớm). Stopping one that has not started yet cancels it. A stopped or already
    /// finished promotion cannot be stopped again.
    /// </summary>
    public void Stop(DateTimeOffset at, TimeSpan storeOffset, string? by)
    {
        switch (StatusAt(at, storeOffset))
        {
            case PromotionStatus.Stopped:
                throw new DomainException("promotion.stopped", $"Khuyến mãi {Code} đã dừng trước đó.");
            case PromotionStatus.Ended:
                throw new DomainException("promotion.ended", $"Khuyến mãi {Code} đã hết hạn, không cần dừng.");
        }

        StoppedAt = at;
        StoppedBy = Guard.Optional(by, 50);
    }

    public PromotionStatus StatusAt(DateTimeOffset now, TimeSpan storeOffset)
    {
        if (IsStopped)
        {
            return PromotionStatus.Stopped;
        }

        var today = DateOnly.FromDateTime(now.ToOffset(storeOffset).DateTime);
        return today < Schedule.StartDate ? PromotionStatus.Upcoming
            : today > Schedule.EndDate ? PromotionStatus.Ended
            : PromotionStatus.Running;
    }

    /// <summary>True when the promotion applies to a sale at <paramref name="now"/> (dates, days and hours).</summary>
    public bool AppliesAt(DateTimeOffset now, TimeSpan storeOffset) =>
        !IsStopped && Schedule.Covers(now.ToOffset(storeOffset).DateTime);

    /// <summary>Immutable snapshot for the pricing engine.</summary>
    public PromotionRule ToRule() => new(Id, Code, Name, Type, Schedule, _items.Select(i => i.ToSpec()).ToList(), ComboPrice);

    private void Apply(string name, PromotionSchedule schedule, IEnumerable<PromotionItemSpec> items, decimal? comboPrice, string? note)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(items);
        var trimmedName = Guard.NotEmpty(name, "promotion.name", "Tên chương trình khuyến mãi không được để trống", NameMaxLength);
        var specs = items.ToList();
        ValidateItems(Type, specs, comboPrice);

        Name = trimmedName;
        Schedule = schedule;
        ComboPrice = Type == PromotionType.ComboPrice ? comboPrice : null;
        Note = Guard.Optional(note);
        _items.Clear();
        _items.AddRange(specs.Select(s => new PromotionItem(s with { Price = s.Role == PromotionItemRole.Discounted ? s.Price : null })));
    }

    private static void ValidateItems(PromotionType type, IReadOnlyList<PromotionItemSpec> items, decimal? comboPrice)
    {
        if (items.Count == 0)
        {
            throw new DomainException("promotion.items", "Chọn ít nhất một sản phẩm cho chương trình khuyến mãi.");
        }

        if (items.Count > MaxItems)
        {
            throw new DomainException("promotion.items", $"Một chương trình khuyến mãi có tối đa {MaxItems} sản phẩm.");
        }

        if (items.Any(i => i.ProductId <= 0))
        {
            throw new DomainException("promotion.items", "Sản phẩm khuyến mãi không hợp lệ.");
        }

        if (items.Any(i => i.Quantity is < 1 or > MaxQuantity))
        {
            throw new DomainException("promotion.quantity", $"Số lượng trong khuyến mãi phải từ 1 đến {MaxQuantity}.");
        }

        switch (type)
        {
            case PromotionType.SpecialPrice:
                if (items.Any(i => i.Role != PromotionItemRole.Discounted))
                {
                    throw new DomainException("promotion.items", "Khuyến mãi giá chỉ gồm các sản phẩm có giá khuyến mãi.");
                }

                if (items.Any(i => i.Price is not > 0))
                {
                    throw new DomainException("promotion.price", "Giá khuyến mãi phải lớn hơn 0 ₫.");
                }

                if (items.Any(i => i.Price != Money.Round(i.Price!.Value)))
                {
                    throw new DomainException("promotion.price", "Giá khuyến mãi phải là số tiền chẵn đồng.");
                }

                EnsureDistinct(items);
                break;

            case PromotionType.BuyXGetY:
                if (items.Count != 2
                    || items.Count(i => i.Role == PromotionItemRole.Buy) != 1
                    || items.Count(i => i.Role == PromotionItemRole.Gift) != 1)
                {
                    throw new DomainException("promotion.items", "Mua X tặng Y cần đúng một sản phẩm mua và một sản phẩm tặng.");
                }

                break;

            case PromotionType.ComboPrice:
                if (items.Any(i => i.Role != PromotionItemRole.ComboPart))
                {
                    throw new DomainException("promotion.items", "Combo chỉ gồm các sản phẩm thành phần.");
                }

                EnsureDistinct(items);
                if (items.Sum(i => i.Quantity) < 2)
                {
                    throw new DomainException("promotion.items", "Combo cần ít nhất 2 sản phẩm (hoặc 2 đơn vị của một sản phẩm).");
                }

                if (comboPrice is not > 0)
                {
                    throw new DomainException("promotion.price", "Giá combo phải lớn hơn 0 ₫.");
                }

                if (comboPrice != Money.Round(comboPrice.Value))
                {
                    throw new DomainException("promotion.price", "Giá combo phải là số tiền chẵn đồng.");
                }

                break;
        }
    }

    private static void EnsureDistinct(IReadOnlyList<PromotionItemSpec> items)
    {
        if (items.Select(i => i.ProductId).Distinct().Count() != items.Count)
        {
            throw new DomainException("promotion.items", "Mỗi sản phẩm chỉ có một dòng trong chương trình khuyến mãi.");
        }
    }
}

/// <summary>Immutable view of a promotion used by <see cref="PromotionEngine"/> (safe to cache at the till).</summary>
public sealed record PromotionRule(
    int PromotionId,
    string Code,
    string Name,
    PromotionType Type,
    PromotionSchedule Schedule,
    IReadOnlyList<PromotionItemSpec> Items,
    decimal? ComboPrice = null);
