using FluentValidation;
using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Authentication;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Sales;
using GroceryPOS.Application.Validation;
using GroceryPOS.Domain.Auditing;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Promotions;

namespace GroceryPOS.Application.Promotions;

public interface IPromotionService
{
    /// <summary>Every promotion, newest first, with its status today. Requires <c>products.view</c>.</summary>
    Task<Result<IReadOnlyList<PromotionDto>>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>One promotion with its products. Requires <c>products.view</c>.</summary>
    Task<Result<PromotionDetailDto>> GetAsync(int promotionId, CancellationToken cancellationToken = default);

    /// <summary>Requires <c>promotions.manage</c>.</summary>
    Task<Result<PromotionDto>> CreateAsync(SavePromotionRequest request, CancellationToken cancellationToken = default);

    /// <summary>Requires <c>promotions.manage</c>. The type is fixed; a stopped promotion cannot be changed.</summary>
    Task<Result<PromotionDto>> UpdateAsync(int promotionId, SavePromotionRequest request, CancellationToken cancellationToken = default);

    /// <summary>Stops a running or upcoming promotion now (dừng sớm). Requires <c>promotions.manage</c>.</summary>
    Task<Result<PromotionDto>> StopAsync(int promotionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Promotions whose dates include today (store calendar), not stopped, for <see cref="PromotionEngine"/> at the till
    /// (which checks days and hours at the moment of the sale). Requires <c>sales.create</c>.
    /// </summary>
    Task<Result<IReadOnlyList<PromotionRule>>> ListForTodayAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Manages promotions (khuyến mãi). Besides the domain rules, a promotion must make sense against today's catalogue
/// when it is saved: its products exist and are on sale, a promotional price is below the current selling price, a
/// combo costs less than its parts bought singly, and the promotion still has a day to run.
/// </summary>
public sealed class PromotionService : IPromotionService
{
    public const string CodePrefix = "KM";
    private const int AuditDetailMax = 480;

    private readonly IPromotionRepository _promotions;
    private readonly IProductRepository _products;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUser _currentUser;
    private readonly IAuditService _audit;
    private readonly TimeProvider _clock;
    private readonly SalesOptions _options;
    private readonly IValidator<SavePromotionRequest> _validator;

    public PromotionService(
        IPromotionRepository promotions,
        IProductRepository products,
        IUnitOfWork unitOfWork,
        ICurrentUser currentUser,
        IAuditService audit,
        TimeProvider clock,
        SalesOptions? options = null,
        IValidator<SavePromotionRequest>? validator = null)
    {
        _promotions = promotions;
        _products = products;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _audit = audit;
        _clock = clock;
        _options = options ?? SalesOptions.Default;
        _validator = validator ?? new SavePromotionRequestValidator();
    }

    private TimeSpan Offset => _options.StoreUtcOffset;

    private DateOnly Today => StoreCalendar.DateOf(_clock.GetUtcNow(), Offset);

    public async Task<Result<IReadOnlyList<PromotionDto>>> ListAsync(CancellationToken cancellationToken = default)
    {
        if (Authorize(Permissions.ProductsView) is { } denied)
        {
            return denied;
        }

        var promotions = await _promotions.ListAsync(cancellationToken);
        var products = await LoadProductsAsync(promotions.SelectMany(p => p.Items).Select(i => i.ProductId), cancellationToken);
        var now = _clock.GetUtcNow();
        IReadOnlyList<PromotionDto> rows = promotions
            .OrderBy(p => Rank(p.StatusAt(now, Offset)))
            .ThenByDescending(p => p.Schedule.StartDate)
            .ThenByDescending(p => p.Id)
            .Select(p => ToDto(p, products, now))
            .ToList();
        return Result.Success(rows);
    }

    public async Task<Result<PromotionDetailDto>> GetAsync(int promotionId, CancellationToken cancellationToken = default)
    {
        if (Authorize(Permissions.ProductsView) is { } denied)
        {
            return denied;
        }

        var promotion = await _promotions.GetByIdAsync(promotionId, cancellationToken);
        if (promotion is null)
        {
            return PromotionErrors.NotFound(promotionId);
        }

        var products = await LoadProductsAsync(promotion.Items.Select(i => i.ProductId), cancellationToken);
        return ToDetail(promotion, products, _clock.GetUtcNow());
    }

    public async Task<Result<PromotionDto>> CreateAsync(SavePromotionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Authorize(Permissions.PromotionsManage, PromotionErrors.Denied) is { } denied)
        {
            return denied;
        }

        var checkedRequest = await CheckAsync(request, cancellationToken);
        if (checkedRequest.IsFailure)
        {
            return checkedRequest.Error;
        }

        var (schedule, products) = checkedRequest.Value;
        var code = SequentialCode.Next(CodePrefix, 4, await _promotions.ListCodesAsync(cancellationToken));
        Promotion promotion;
        try
        {
            promotion = new Promotion(code, request.Name, request.Type, schedule, ToSpecs(request), request.ComboPrice, request.Note);
        }
        catch (DomainException ex)
        {
            return SaleErrors.From(ex);
        }

        _promotions.Add(promotion);
        _audit.Record(AuditActions.PromotionCreated, nameof(Promotion), promotion.Code, Truncate(Describe(promotion, products, codes: true)));
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return ToDto(promotion, products, _clock.GetUtcNow());
    }

    public async Task<Result<PromotionDto>> UpdateAsync(int promotionId, SavePromotionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Authorize(Permissions.PromotionsManage, PromotionErrors.Denied) is { } denied)
        {
            return denied;
        }

        var promotion = await _promotions.GetByIdAsync(promotionId, cancellationToken);
        if (promotion is null)
        {
            return PromotionErrors.NotFound(promotionId);
        }

        if (promotion.IsStopped)
        {
            return PromotionErrors.Stopped(promotion.Code);
        }

        if (request.Type != promotion.Type)
        {
            return PromotionErrors.TypeChanged;
        }

        var checkedRequest = await CheckAsync(request, cancellationToken);
        if (checkedRequest.IsFailure)
        {
            return checkedRequest.Error;
        }

        var (schedule, products) = checkedRequest.Value;
        var oldProducts = await LoadProductsAsync(promotion.Items.Select(i => i.ProductId), cancellationToken);
        var before = Describe(promotion, oldProducts, codes: true);
        try
        {
            promotion.Update(request.Name, schedule, ToSpecs(request), request.ComboPrice, request.Note);
        }
        catch (DomainException ex)
        {
            return SaleErrors.From(ex);
        }

        var after = Describe(promotion, products, codes: true);
        _audit.Record(AuditActions.PromotionUpdated, nameof(Promotion), promotion.Code,
            Truncate(before == after ? after : $"{before} → {after}"));
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return ToDto(promotion, products, _clock.GetUtcNow());
    }

    public async Task<Result<PromotionDto>> StopAsync(int promotionId, CancellationToken cancellationToken = default)
    {
        if (Authorize(Permissions.PromotionsManage, PromotionErrors.Denied) is { } denied)
        {
            return denied;
        }

        var promotion = await _promotions.GetByIdAsync(promotionId, cancellationToken);
        if (promotion is null)
        {
            return PromotionErrors.NotFound(promotionId);
        }

        var now = _clock.GetUtcNow();
        var wasUpcoming = promotion.StatusAt(now, Offset) == PromotionStatus.Upcoming;
        try
        {
            promotion.Stop(now, Offset, _currentUser.Session?.Username);
        }
        catch (DomainException ex)
        {
            return Error.Conflict(ex.Message);
        }

        _audit.Record(AuditActions.PromotionStopped, nameof(Promotion), promotion.Code,
            $"{promotion.Name} · {promotion.Schedule.Describe()}{(wasUpcoming ? " · hủy trước khi bắt đầu" : string.Empty)}");
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        var products = await LoadProductsAsync(promotion.Items.Select(i => i.ProductId), cancellationToken);
        return ToDto(promotion, products, now);
    }

    public async Task<Result<IReadOnlyList<PromotionRule>>> ListForTodayAsync(CancellationToken cancellationToken = default)
    {
        if (Authorize(Permissions.SalesCreate) is { } denied)
        {
            return denied;
        }

        var promotions = await _promotions.ListOnDateAsync(Today, cancellationToken);
        IReadOnlyList<PromotionRule> rules = promotions
            .Where(p => !p.IsStopped && p.Schedule.IncludesDate(Today))
            .OrderBy(p => p.Id)
            .Select(p => p.ToRule())
            .ToList();
        return Result.Success(rules);
    }

    // ---- checks ---------------------------------------------------------------------------------

    private async Task<Result<(PromotionSchedule Schedule, IReadOnlyDictionary<int, Product> Products)>> CheckAsync(
        SavePromotionRequest request, CancellationToken cancellationToken)
    {
        if (_validator.Check(request) is { IsFailure: true } invalid)
        {
            return invalid.Error;
        }

        PromotionSchedule schedule;
        try
        {
            schedule = PromotionSchedule.Create(request.StartDate, request.EndDate, request.Days, request.StartTime, request.EndTime);
        }
        catch (DomainException ex)
        {
            return SaleErrors.From(ex);
        }

        if (schedule.EndDate < Today)
        {
            return PromotionErrors.AlreadyEnded;
        }

        var products = await LoadProductsAsync(request.Items.Select(i => i.ProductId), cancellationToken);
        foreach (var item in request.Items)
        {
            if (!products.TryGetValue(item.ProductId, out var product))
            {
                return PromotionErrors.ProductMissing(item.ProductId);
            }

            if (!product.IsActive)
            {
                return PromotionErrors.ProductInactive(product.Name);
            }

            if (request.Type == PromotionType.SpecialPrice && item.Price is { } price && price >= product.SellPrice)
            {
                return Error.Validation(
                    $"Giá khuyến mãi của \"{product.Name}\" ({Vnd.Format(price)}) phải thấp hơn giá bán hiện tại ({Vnd.Format(product.SellPrice)}/{product.Unit}).");
            }
        }

        if (request.Type == PromotionType.ComboPrice && request.ComboPrice is { } comboPrice)
        {
            var regular = request.Items.Sum(i => i.Quantity * products[i.ProductId].SellPrice);
            if (comboPrice >= regular)
            {
                return Error.Validation(
                    $"Giá combo ({Vnd.Format(comboPrice)}) phải thấp hơn tổng giá mua lẻ ({Vnd.Format(regular)}).");
            }
        }

        return (schedule, products);
    }

    private static IEnumerable<PromotionItemSpec> ToSpecs(SavePromotionRequest request) =>
        request.Items.Select(i => new PromotionItemSpec(i.ProductId, i.Role, i.Quantity, i.Price));

    private async Task<IReadOnlyDictionary<int, Product>> LoadProductsAsync(IEnumerable<int> ids, CancellationToken cancellationToken)
    {
        var distinct = ids.Where(id => id > 0).Distinct().ToList();
        var products = await _products.GetByIdsAsync(distinct, cancellationToken);
        return products.ToDictionary(p => p.Id);
    }

    // ---- mapping --------------------------------------------------------------------------------

    private PromotionDto ToDto(Promotion promotion, IReadOnlyDictionary<int, Product> products, DateTimeOffset now) =>
        new(promotion.Id, promotion.Code, promotion.Name, promotion.Type,
            promotion.Schedule.StartDate, promotion.Schedule.EndDate, promotion.Schedule.Days,
            promotion.Schedule.StartTime, promotion.Schedule.EndTime,
            promotion.StatusAt(now, Offset), promotion.Items.Select(i => i.ProductId).Distinct().Count(),
            Summarize(promotion, products, codes: false), promotion.StoppedAt, promotion.StoppedBy);

    private PromotionDetailDto ToDetail(Promotion promotion, IReadOnlyDictionary<int, Product> products, DateTimeOffset now)
    {
        var items = promotion.Items
            .Select(i => products.TryGetValue(i.ProductId, out var p)
                ? new PromotionItemDto(p.Id, p.Code, p.Name, p.Unit, i.Role, i.Quantity, i.Price, p.SellPrice, p.CostPrice, p.IsActive)
                : new PromotionItemDto(i.ProductId, $"#{i.ProductId}", "(sản phẩm không còn)", string.Empty, i.Role, i.Quantity, i.Price, 0, 0, false))
            .ToList();
        return new PromotionDetailDto(ToDto(promotion, products, now), items, promotion.ComboPrice, promotion.Note);
    }

    /// <summary>"Mua 2 Coca lon tặng 1 Coca lon" / "2 Mì Hảo Hảo + 1 Trứng = 15.000 ₫" / "Sữa TH 1L 28.000 ₫, …".</summary>
    internal static string Summarize(Promotion promotion, IReadOnlyDictionary<int, Product> products, bool codes)
    {
        string Name(int id) => products.TryGetValue(id, out var p) ? (codes ? p.Code : p.Name) : $"#{id}";

        switch (promotion.Type)
        {
            case PromotionType.SpecialPrice:
                return string.Join(", ", promotion.Items.Select(i => $"{Name(i.ProductId)} {Vnd.Format(i.Price ?? 0)}"));
            case PromotionType.BuyXGetY:
                var buy = promotion.Items.First(i => i.Role == PromotionItemRole.Buy);
                var gift = promotion.Items.First(i => i.Role == PromotionItemRole.Gift);
                return $"Mua {buy.Quantity} {Name(buy.ProductId)} tặng {gift.Quantity} {Name(gift.ProductId)}";
            default:
                return string.Join(" + ", promotion.Items.Select(i => $"{i.Quantity} {Name(i.ProductId)}"))
                    + $" = {Vnd.Format(promotion.ComboPrice ?? 0)}";
        }
    }

    private static string Describe(Promotion promotion, IReadOnlyDictionary<int, Product> products, bool codes) =>
        $"{promotion.Name} · {PromotionText.TypeName(promotion.Type)} · {promotion.Schedule.Describe()} · {Summarize(promotion, products, codes)}";

    private static string Truncate(string text) => text.Length <= AuditDetailMax ? text : text[..(AuditDetailMax - 1)] + "…";

    private static int Rank(PromotionStatus status) => status switch
    {
        PromotionStatus.Running => 0,
        PromotionStatus.Upcoming => 1,
        _ => 2,
    };

    private Error? Authorize(string permission, Error? denied = null)
    {
        if (_currentUser.Session is null)
        {
            return AuthErrors.NotAuthenticated;
        }

        return _currentUser.HasPermission(permission) ? null : denied ?? Error.Forbidden();
    }
}
