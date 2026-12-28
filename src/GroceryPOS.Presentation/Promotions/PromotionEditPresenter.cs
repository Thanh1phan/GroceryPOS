using System.Globalization;
using FluentValidation;
using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Catalog;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Promotions;
using GroceryPOS.Application.Sales;
using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Promotions;
using GroceryPOS.Presentation.Mvp;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Presentation.Promotions;

/// <summary>One product of the promotion being edited, with today's catalogue prices (all per base unit).</summary>
public sealed record PromotionLine(
    int ProductId,
    string ProductCode,
    string ProductName,
    string Unit,
    decimal RegularPrice,
    decimal CostPrice,
    bool ProductActive,
    PromotionItemRole Role,
    int Quantity,
    decimal? Price)
{
    public string RoleName => Role switch
    {
        PromotionItemRole.Buy => "Mua",
        PromotionItemRole.Gift => "Tặng",
        PromotionItemRole.ComboPart => "Trong combo",
        _ => "Giảm giá",
    };

    /// <summary>Saving per unit at the promotional price (giá khuyến mãi only).</summary>
    public decimal? Saving => Price is { } price && Role == PromotionItemRole.Discounted ? RegularPrice - price : null;

    /// <summary>Saving in percent of today's selling price, one decimal (giá khuyến mãi only).</summary>
    public decimal? SavingPercent => Saving is { } saving && RegularPrice > 0 ? Math.Round(saving / RegularPrice * 100, 1, MidpointRounding.AwayFromZero) : null;

    /// <summary>The promotional price sells at or below cost.</summary>
    public bool BelowCost => Role == PromotionItemRole.Discounted && Price is { } price && CostPrice > 0 && price <= CostPrice;

    /// <summary>The promotional price is not below today's selling price (the service refuses it).</summary>
    public bool NotCheaper => Role == PromotionItemRole.Discounted && Price is { } price && price >= RegularPrice;

    /// <summary>Text color of the row: red for a stopped product or a loss, amber for a price that is not cheaper.</summary>
    public Tone Tone => !ProductActive || BelowCost ? Tone.Danger : NotCheaper ? Tone.Warning : Tone.Normal;

    public static PromotionLine From(ProductListItem product, PromotionItemRole role, int quantity = 1, decimal? price = null)
    {
        ArgumentNullException.ThrowIfNull(product);
        return new(product.Id, product.Code, product.Name, product.Unit, product.SellPrice, product.CostPrice, product.IsActive, role, quantity, price);
    }

    public static PromotionLine From(PromotionItemDto item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new(item.ProductId, item.ProductCode, item.ProductName, item.Unit, item.RegularPrice, item.CostPrice, item.ProductActive,
            item.Role, item.Quantity, item.Price);
    }
}

/// <summary>Fields of the promotion dialog a validation message can point at.</summary>
public enum PromotionField
{
    Name,
    StartDate,
    EndDate,
    Days,
    StartTime,
    EndTime,
    ComboPrice,
    Note,
    Lines,
}

/// <summary>The add/edit promotion dialog as seen by its presenter.</summary>
public interface IPromotionEditView : IView
{
    string PromotionName { get; }

    DateOnly? StartDate { get; }

    DateOnly? EndDate { get; }

    /// <summary>The weekdays ticked; <see cref="PromotionDays.Every"/> when none is.</summary>
    PromotionDays Days { get; }

    /// <summary>"Chỉ áp dụng trong khung giờ" is ticked.</summary>
    bool UseTimeWindow { get; }

    string StartTimeText { get; }

    string EndTimeText { get; }

    decimal? ComboPrice { get; }

    string Note { get; }

    /// <summary>Refills the product grid from <see cref="PromotionEditPresenter.Lines"/>, selecting row <paramref name="select"/> (or keeping the selection).</summary>
    void RenderLines(int? select = null);

    /// <summary>The live line under the products.</summary>
    void RenderSummary(string text, Tone tone);

    void FocusField(PromotionField field);

    /// <summary>The product search; null when the user backed out.</summary>
    ProductListItem? PickProduct(IReadOnlyList<ProductListItem> catalog, string title);
}

/// <summary>
/// Add/edit/copy/view one promotion. The products live here (the view only draws them): giá khuyến mãi takes any
/// number of products, each with its promotional price per base unit ("Giảm %" fills them all at once, rounded
/// to 100 ₫); mua X tặng Y takes one product to buy and one to give (the same product is allowed); a combo takes its
/// parts with how many of each, plus one combo price. A live line shows the saving and flags a promotion that sells
/// at or below cost, which must be confirmed before saving. Everything the service will refuse is caught first and
/// focused (dates, hours, weekdays, prices not below today's selling price, a combo not below its parts).
/// </summary>
public sealed class PromotionEditPresenter : Presenter<IPromotionEditView>
{
    /// <summary>A new promotion runs for a week unless changed.</summary>
    public const int DefaultDays = 7;

    private readonly List<PromotionLine> _lines = new();
    private readonly TimeProvider _clock;
    private readonly TimeSpan _storeOffset;
    private IReadOnlyList<ProductListItem>? _catalog;

    public PromotionEditPresenter(IServiceScopeFactory scopeFactory, ICurrentUser currentUser, TimeProvider clock)
        : base(scopeFactory)
    {
        ArgumentNullException.ThrowIfNull(currentUser);
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        CanManage = currentUser.HasPermission(Permissions.PromotionsManage);
        using var scope = scopeFactory.CreateScope();
        _storeOffset = (scope.ServiceProvider.GetService<SalesOptions>() ?? SalesOptions.Default).StoreUtcOffset;
    }

    public bool CanManage { get; }

    public PromotionEditorRequest Request { get; private set; } = new(PromotionType.SpecialPrice);

    public PromotionType Type => Request.Type;

    /// <summary>The saved promotion being edited or viewed; null when creating (also when copying).</summary>
    public PromotionDetailDto? Detail => Request.Copy ? null : Request.Detail;

    public bool IsNew => Detail is null;

    /// <summary>Without <c>promotions.manage</c>, or once stopped, the dialog only shows the promotion.</summary>
    public bool IsReadOnly => !CanManage || Detail?.Promotion.Status == PromotionStatus.Stopped;

    public IReadOnlyList<PromotionLine> Lines => _lines;

    /// <summary>Lines of a copied promotion left out because their product is no longer sold.</summary>
    public IReadOnlyList<string> DroppedOnCopy { get; private set; } = [];

    public DateOnly Today => StoreCalendar.DateOf(_clock.GetUtcNow(), _storeOffset);

    public string Title => Request switch
    {
        { Copy: true, Detail: { } source } => $"Sao chép khuyến mãi {source.Promotion.Code}",
        { Detail: { } detail } when IsReadOnly => $"Khuyến mãi {detail.Promotion.Code}",
        { Detail: { } detail } => $"Sửa khuyến mãi {detail.Promotion.Code}",
        _ => $"Tạo khuyến mãi – {PromotionText.TypeName(Type)}",
    };

    /// <summary>What this type of promotion does, plus the status of a saved one.</summary>
    public string Header
    {
        get
        {
            var text = Type switch
            {
                PromotionType.BuyXGetY =>
                    "Mua X tặng Y: khách mua đủ số lượng sản phẩm mua thì được tặng sản phẩm tặng (có thể là chính sản phẩm đó). Hàng tặng vẫn trừ tồn kho.",
                PromotionType.ComboPrice =>
                    "Giá combo: khách mua đủ bộ sản phẩm dưới đây thì cả bộ tính một giá; phần lẻ ngoài bộ tính giá thường.",
                _ => "Giá khuyến mãi: các sản phẩm dưới đây bán theo giá khuyến mãi trong thời gian chạy chương trình.",
            };
            text += " Số lượng và giá tính theo đơn vị tính cơ bản; lốc/thùng được tính theo số đơn vị bên trong.";
            if (Detail is { } detail)
            {
                var promotion = detail.Promotion;
                text += $"\nTrạng thái: {promotion.StatusName}";
                if (promotion.StoppedAt is { } at)
                {
                    text += $" lúc {at.ToOffset(_storeOffset):dd/MM/yyyy HH:mm}{(string.IsNullOrWhiteSpace(promotion.StoppedBy) ? string.Empty : $" bởi {promotion.StoppedBy}")} – không sửa được nữa, dùng \"Sao chép\" để chạy lại.";
                }
                else if (!CanManage)
                {
                    text += " – bạn chỉ xem được, không có quyền sửa.";
                }
                else
                {
                    text += ".";
                }
            }

            if (DroppedOnCopy.Count > 0)
            {
                text += $"\nĐã bỏ sản phẩm ngừng kinh doanh: {string.Join(", ", DroppedOnCopy)}.";
            }

            return text;
        }
    }

    public string InitialName => Request.Detail?.Promotion.Name ?? string.Empty;

    public DateOnly InitialStartDate => Detail?.Promotion.StartDate ?? Today;

    /// <summary>A copy keeps the length of the original (capped at the maximum); a new promotion runs a week.</summary>
    public DateOnly InitialEndDate
    {
        get
        {
            if (Detail is { } detail)
            {
                return detail.Promotion.EndDate;
            }

            var length = Request.Detail is { } source
                ? Math.Clamp(source.Promotion.EndDate.DayNumber - source.Promotion.StartDate.DayNumber + 1, 1, PromotionSchedule.MaxDays)
                : DefaultDays;
            return Today.AddDays(length - 1);
        }
    }

    public PromotionDays InitialDays => Request.Detail?.Promotion.Days ?? PromotionDays.Every;

    public bool InitialUseTimeWindow => Request.Detail?.Promotion.StartTime is not null;

    public string InitialStartTime => FormatTime(Request.Detail?.Promotion.StartTime);

    public string InitialEndTime => FormatTime(Request.Detail?.Promotion.EndTime);

    public decimal? InitialComboPrice => Request.Detail?.ComboPrice;

    public string InitialNote => Request.Detail?.Note ?? string.Empty;

    /// <summary>Chooses what the dialog edits; call before the view is built.</summary>
    public PromotionEditPresenter For(PromotionEditorRequest request)
    {
        Request = request ?? throw new ArgumentNullException(nameof(request));
        if (request.Detail is { } detail && detail.Promotion.Type != request.Type)
        {
            throw new ArgumentException("The request type must match the promotion's type.", nameof(request));
        }

        _lines.Clear();
        var items = request.Detail?.Items ?? [];
        if (request.Copy)
        {
            DroppedOnCopy = items.Where(i => !i.ProductActive).Select(i => i.ProductName).Distinct().ToList();
            items = items.Where(i => i.ProductActive).ToList();
        }

        _lines.AddRange(items.OrderBy(i => i.Role).Select(PromotionLine.From));
        return this;
    }

    // ---- time --------------------------------------------------------------------------------------------

    public static string FormatTime(TimeOnly? time) => time is { } t ? t.ToString("HH:mm", CultureInfo.InvariantCulture) : string.Empty;

    /// <summary>
    /// Reads a clock time as typed at the counter: "17:00", "7:30", "17h", "17h30", "17g", "1730", "17". Blank is
    /// <c>null</c> with success; anything else unreadable or out of range fails.
    /// </summary>
    public static bool TryParseTime(string? text, out TimeOnly? time)
    {
        time = null;
        var value = (text ?? string.Empty).Trim().ToLowerInvariant().Replace(" ", string.Empty, StringComparison.Ordinal);
        if (value.Length == 0)
        {
            return true;
        }

        string hourPart;
        var minutePart = string.Empty;
        var separator = value.IndexOfAny([':', 'h', 'g', '.']);
        if (separator >= 0)
        {
            hourPart = value[..separator];
            minutePart = value[(separator + 1)..];
        }
        else if (value.Length is 3 or 4)
        {
            hourPart = value[..^2];
            minutePart = value[^2..];
        }
        else
        {
            hourPart = value;
        }

        if (!int.TryParse(hourPart, NumberStyles.None, CultureInfo.InvariantCulture, out var hour) || hourPart.Length is 0 or > 2)
        {
            return false;
        }

        var minute = 0;
        if (minutePart.Length > 0
            && (minutePart.Length > 2 || !int.TryParse(minutePart, NumberStyles.None, CultureInfo.InvariantCulture, out minute)))
        {
            return false;
        }

        if (hour == 24 && minute == 0)
        {
            time = new TimeOnly(23, 59); // "đến 24h" = until the end of the day
            return true;
        }

        if (hour > 23 || minute > 59)
        {
            return false;
        }

        time = new TimeOnly(hour, minute);
        return true;
    }

    // ---- products ----------------------------------------------------------------------------------------

    /// <summary>Loads the catalogue for the product search once; false after showing the error.</summary>
    public async Task<bool> EnsureCatalogAsync()
    {
        if (_catalog is not null)
        {
            return true;
        }

        var result = await UseAsync<IProductService, Result<IReadOnlyList<ProductListItem>>>(s => s.ListAsync());
        if (!ViewAlive)
        {
            return false;
        }

        if (result.IsFailure)
        {
            View.ToastError(result.Error.Message, Title);
            return false;
        }

        _catalog = result.Value;
        return true;
    }

    /// <summary>Giá khuyến mãi / combo: search a product and add it (F3).</summary>
    public async Task AddProductAsync()
    {
        if (IsReadOnly || Type == PromotionType.BuyXGetY || !await EnsureCatalogAsync())
        {
            return;
        }

        if (View.PickProduct(ActiveCatalog(), "Chọn sản phẩm khuyến mãi") is { } product && ViewAlive)
        {
            AddProduct(product);
        }
    }

    /// <summary>Mua X tặng Y: search the product to buy (<see cref="PromotionItemRole.Buy"/>) or to give (<see cref="PromotionItemRole.Gift"/>).</summary>
    public async Task PickRoleProductAsync(PromotionItemRole role)
    {
        if (IsReadOnly || Type != PromotionType.BuyXGetY || !await EnsureCatalogAsync())
        {
            return;
        }

        var title = role == PromotionItemRole.Gift ? "Chọn sản phẩm tặng" : "Chọn sản phẩm mua";
        if (View.PickProduct(ActiveCatalog(), title) is { } product && ViewAlive)
        {
            SetRoleProduct(role, product);
        }
    }

    /// <summary>Adds a product to a giá khuyến mãi or combo promotion; a product already there is selected instead.</summary>
    public void AddProduct(ProductListItem product)
    {
        ArgumentNullException.ThrowIfNull(product);
        if (IsReadOnly || Type == PromotionType.BuyXGetY)
        {
            return;
        }

        if (!product.IsActive)
        {
            View.ShowWarning($"Sản phẩm \"{product.Name}\" đã ngừng kinh doanh.", Title);
            return;
        }

        var existing = _lines.FindIndex(l => l.ProductId == product.Id);
        if (existing >= 0)
        {
            View.RenderLines(existing);
            View.ToastError($"\"{product.Name}\" đã có trong chương trình – sửa ở dòng {existing + 1}.", Title);
            return;
        }

        if (_lines.Count >= Promotion.MaxItems)
        {
            View.ShowWarning($"Một chương trình khuyến mãi có tối đa {Promotion.MaxItems} sản phẩm.", Title);
            return;
        }

        _lines.Add(Type == PromotionType.ComboPrice
            ? PromotionLine.From(product, PromotionItemRole.ComboPart)
            : PromotionLine.From(product, PromotionItemRole.Discounted));
        View.RenderLines(_lines.Count - 1);
        RefreshSummary();
    }

    /// <summary>Mua X tặng Y: sets the product to buy or to give, keeping the quantity already typed for that role.</summary>
    public void SetRoleProduct(PromotionItemRole role, ProductListItem product)
    {
        ArgumentNullException.ThrowIfNull(product);
        if (IsReadOnly || Type != PromotionType.BuyXGetY || role is not (PromotionItemRole.Buy or PromotionItemRole.Gift))
        {
            return;
        }

        if (!product.IsActive)
        {
            View.ShowWarning($"Sản phẩm \"{product.Name}\" đã ngừng kinh doanh.", Title);
            return;
        }

        var index = _lines.FindIndex(l => l.Role == role);
        var quantity = index >= 0 ? _lines[index].Quantity : role == PromotionItemRole.Buy ? 2 : 1;
        var line = PromotionLine.From(product, role, quantity);
        if (index >= 0)
        {
            _lines[index] = line;
        }
        else
        {
            _lines.Add(line);
        }

        _lines.Sort((a, b) => a.Role.CompareTo(b.Role)); // mua above tặng
        View.RenderLines(_lines.IndexOf(line));
        RefreshSummary();
    }

    /// <summary>Mua X tặng Y: the gift is the product bought ("mua 2 tặng 1").</summary>
    public void GiftSameAsBuy()
    {
        if (IsReadOnly || Type != PromotionType.BuyXGetY)
        {
            return;
        }

        var buy = _lines.FirstOrDefault(l => l.Role == PromotionItemRole.Buy);
        if (buy is null)
        {
            View.ShowWarning("Chọn sản phẩm mua trước.", Title);
            return;
        }

        var index = _lines.FindIndex(l => l.Role == PromotionItemRole.Gift);
        var gift = buy with { Role = PromotionItemRole.Gift, Quantity = index >= 0 ? _lines[index].Quantity : 1, Price = null };
        if (index >= 0)
        {
            _lines[index] = gift;
        }
        else
        {
            _lines.Add(gift);
        }

        View.RenderLines(_lines.IndexOf(gift));
        RefreshSummary();
    }

    /// <summary>Stores what was typed for row <paramref name="index"/> (quantity for mua/tặng/combo, price for giá khuyến mãi).</summary>
    public void UpdateLine(int index, int quantity, decimal? price)
    {
        if (IsReadOnly || index < 0 || index >= _lines.Count)
        {
            return;
        }

        var line = _lines[index];
        var updated = line.Role == PromotionItemRole.Discounted
            ? line with { Price = price is > 0 ? price : null }
            : line with { Quantity = quantity };
        if (updated == line)
        {
            return;
        }

        _lines[index] = updated;
        View.RenderLines(index);
        RefreshSummary();
    }

    public void RemoveLine(int index)
    {
        if (IsReadOnly || index < 0 || index >= _lines.Count)
        {
            return;
        }

        _lines.RemoveAt(index);
        View.RenderLines(_lines.Count == 0 ? null : Math.Min(index, _lines.Count - 1));
        RefreshSummary();
    }

    /// <summary>
    /// The promotional price for <paramref name="percent"/> off <paramref name="regularPrice"/>, rounded to the
    /// nearest 100 ₫ (prices below 1.000 ₫ to the đồng), never up to the regular price itself; null when nothing is
    /// left below the regular price.
    /// </summary>
    public static decimal? PriceForPercent(decimal regularPrice, decimal percent)
    {
        if (regularPrice <= 0 || percent <= 0 || percent >= 100)
        {
            return null;
        }

        var raw = regularPrice * (100 - percent) / 100;
        var price = regularPrice >= 1_000
            ? Math.Round(raw / 100, MidpointRounding.AwayFromZero) * 100
            : Math.Round(raw, MidpointRounding.AwayFromZero);
        if (price >= regularPrice || price <= 0)
        {
            price = Math.Floor(raw); // a tiny discount must still be a discount
        }

        return price > 0 && price < regularPrice ? price : null;
    }

    /// <summary>Giá khuyến mãi: sets every line to <paramref name="percent"/> off today's price ("Giảm %").</summary>
    public void ApplyPercent(decimal percent)
    {
        if (IsReadOnly || Type != PromotionType.SpecialPrice)
        {
            return;
        }

        if (percent is <= 0 or >= 100)
        {
            View.ShowWarning("Nhập mức giảm từ 1 đến 99%.", Title);
            return;
        }

        if (_lines.Count == 0)
        {
            View.ShowWarning("Thêm sản phẩm trước khi giảm theo %.", Title);
            return;
        }

        var skipped = new List<string>();
        for (var i = 0; i < _lines.Count; i++)
        {
            if (PriceForPercent(_lines[i].RegularPrice, percent) is { } price)
            {
                _lines[i] = _lines[i] with { Price = price };
            }
            else
            {
                skipped.Add(_lines[i].ProductName);
            }
        }

        View.RenderLines();
        RefreshSummary();
        if (skipped.Count > 0)
        {
            View.ShowWarning($"Không tính được giá giảm {percent.ToString("0.#", Vnd.Culture)}% cho: {string.Join(", ", skipped)} (giá bán quá thấp). Hãy nhập giá cho các dòng này.", Title);
        }
    }

    // ---- live summary ------------------------------------------------------------------------------------

    public void RefreshSummary()
    {
        if (!ViewAlive)
        {
            return;
        }

        var (text, tone) = Summarize(Type == PromotionType.ComboPrice ? View.ComboPrice : null);
        View.RenderSummary(text, tone);
    }

    /// <summary>The live line under the products for the current lines (and combo price).</summary>
    public (string Text, Tone Tone) Summarize(decimal? comboPrice)
    {
        var inactive = _lines.Where(l => !l.ProductActive).Select(l => l.ProductName).Distinct().ToList();
        var (text, tone) = Type switch
        {
            PromotionType.BuyXGetY => SummarizeBuyXGetY(),
            PromotionType.ComboPrice => SummarizeCombo(comboPrice),
            _ => SummarizeSpecialPrice(),
        };
        if (inactive.Count > 0)
        {
            text += $"\nĐã ngừng kinh doanh: {string.Join(", ", inactive)} – bỏ các dòng này trước khi lưu.";
            tone = Tone.Danger;
        }

        return (text, tone);
    }

    private (string, Tone) SummarizeSpecialPrice()
    {
        if (_lines.Count == 0)
        {
            return ("Thêm sản phẩm (F3), rồi nhập giá khuyến mãi cho từng dòng hoặc dùng \"Giảm %\" cho tất cả.", Tone.Muted);
        }

        var priced = _lines.Where(l => l.Price is not null).ToList();
        var parts = new List<string> { $"{_lines.Count} sản phẩm" };
        if (priced.Count < _lines.Count)
        {
            parts.Add($"{_lines.Count - priced.Count} dòng chưa có giá khuyến mãi");
        }

        var valid = priced.Where(l => !l.NotCheaper && l.RegularPrice > 0).ToList();
        if (valid.Count > 0)
        {
            var min = valid.Min(l => l.SavingPercent ?? 0);
            var max = valid.Max(l => l.SavingPercent ?? 0);
            parts.Add(min == max ? $"giảm {Percent(min)}" : $"giảm từ {Percent(min)} đến {Percent(max)}");
        }

        var text = string.Join(" · ", parts);
        var tone = priced.Count < _lines.Count ? Tone.Muted : Tone.Success;
        var notCheaper = priced.Where(l => l.NotCheaper).Select(l => l.ProductName).ToList();
        if (notCheaper.Count > 0)
        {
            text += $"\nKhông thấp hơn giá bán hiện tại: {string.Join(", ", notCheaper)}.";
            tone = Tone.Warning;
        }

        var loss = priced.Where(l => l.BelowCost).ToList();
        if (loss.Count > 0)
        {
            text += "\nBán không có lãi: " + string.Join(", ", loss.Select(l => $"{l.ProductName} (giá vốn {Vnd.Format(l.CostPrice)})")) + ".";
            tone = Tone.Danger;
        }

        return (text, tone);
    }

    private (string, Tone) SummarizeBuyXGetY()
    {
        var buy = _lines.FirstOrDefault(l => l.Role == PromotionItemRole.Buy);
        var gift = _lines.FirstOrDefault(l => l.Role == PromotionItemRole.Gift);
        if (buy is null || gift is null)
        {
            return (buy is null ? "Chọn sản phẩm mua và sản phẩm tặng." : "Chọn sản phẩm tặng (hoặc \"Tặng chính sản phẩm này\").", Tone.Muted);
        }

        var paid = buy.Quantity * buy.RegularPrice;
        var given = gift.Quantity * gift.RegularPrice;
        var text = $"Mua {buy.Quantity} {buy.ProductName} ({Vnd.Format(paid)}) tặng {gift.Quantity} {gift.ProductName} (trị giá {Vnd.Format(given)})";
        if (paid + given > 0)
        {
            text += $" · khách được lợi {Percent(Math.Round(given / (paid + given) * 100, 1, MidpointRounding.AwayFromZero))}";
        }

        var cost = (buy.Quantity * buy.CostPrice) + (gift.Quantity * gift.CostPrice);
        if (buy.CostPrice > 0 && paid <= cost)
        {
            return (text + $"\nBán không có lãi: tiền thu {Vnd.Format(paid)} không cao hơn giá vốn cả hàng mua và hàng tặng ({Vnd.Format(cost)}).", Tone.Danger);
        }

        return (text + (cost > 0 ? $" · lãi mỗi lần {Vnd.Format(paid - cost)}" : string.Empty), Tone.Success);
    }

    private (string, Tone) SummarizeCombo(decimal? comboPrice)
    {
        if (_lines.Count == 0)
        {
            return ("Thêm các sản phẩm trong combo (F3), nhập số lượng của mỗi sản phẩm và giá combo.", Tone.Muted);
        }

        var regular = _lines.Sum(l => l.Quantity * l.RegularPrice);
        var cost = _lines.Sum(l => l.Quantity * l.CostPrice);
        var text = $"1 combo: {string.Join(" + ", _lines.Select(l => $"{l.Quantity} {l.ProductName}"))} · mua lẻ {Vnd.Format(regular)}";
        if (_lines.Sum(l => l.Quantity) < 2)
        {
            return (text + "\nCombo cần ít nhất 2 sản phẩm (hoặc 2 đơn vị của một sản phẩm).", Tone.Warning);
        }

        if (comboPrice is not > 0)
        {
            return (text + " · nhập giá combo.", Tone.Muted);
        }

        var price = comboPrice.Value;
        if (price >= regular)
        {
            return (text + $"\nGiá combo {Vnd.Format(price)} phải thấp hơn tổng giá mua lẻ.", Tone.Warning);
        }

        text += $" → combo {Vnd.Format(price)} (giảm {Vnd.Format(regular - price)}, {Percent(Math.Round((regular - price) / regular * 100, 1, MidpointRounding.AwayFromZero))})";
        if (cost > 0 && price <= cost)
        {
            return (text + $"\nBán không có lãi: giá combo không cao hơn giá vốn ({Vnd.Format(cost)}).", Tone.Danger);
        }

        return (text + (cost > 0 ? $" · lãi {Vnd.Format(price - cost)}/combo" : string.Empty), Tone.Success);
    }

    private static string Percent(decimal value) => value.ToString("0.#", Vnd.Culture) + "%";

    // ---- save --------------------------------------------------------------------------------------------

    /// <summary>
    /// Checks and saves; returns the message for the error banner, "" when the user went back to fix a loss, or
    /// null when saved.
    /// </summary>
    public Task<string?> SaveAsync() => UseScopeAsync<string?>(async services =>
    {
        if (IsReadOnly)
        {
            return CanManage ? $"Khuyến mãi {Detail?.Promotion.Code} đã dừng, không sửa được nữa." : "Bạn không có quyền quản lý khuyến mãi.";
        }

        var built = BuildRequest();
        if (built.Problem is { } problem)
        {
            return Fail(problem.Field, problem.Message);
        }

        var request = built.Request!;
        if (LineProblem() is { } lineProblem)
        {
            if (lineProblem.Index is { } index)
            {
                View.RenderLines(index);
            }

            return Fail(PromotionField.Lines, lineProblem.Message);
        }

        var validator = services.GetRequiredService<IValidator<SavePromotionRequest>>();
        if (FormInput.FirstError(validator, request) is { } invalid)
        {
            return Fail(FieldOf(invalid.Field), invalid.Message);
        }

        try
        {
            PromotionSchedule.Create(request.StartDate, request.EndDate, request.Days, request.StartTime, request.EndTime);
        }
        catch (DomainException ex)
        {
            return Fail(ex.Code == "promotion.days" ? PromotionField.Days : ex.Code == "promotion.hours" ? PromotionField.StartTime : PromotionField.EndDate, ex.Message);
        }

        if (request.EndDate < Today)
        {
            return Fail(PromotionField.EndDate, PromotionErrors.AlreadyEnded.Message);
        }

        if (Type == PromotionType.ComboPrice && request.ComboPrice is { } combo)
        {
            var regular = _lines.Sum(l => l.Quantity * l.RegularPrice);
            if (combo >= regular)
            {
                return Fail(PromotionField.ComboPrice, $"Giá combo ({Vnd.Format(combo)}) phải thấp hơn tổng giá mua lẻ ({Vnd.Format(regular)}).");
            }
        }

        var (_, tone) = Summarize(request.ComboPrice);
        if (tone == Tone.Danger
            && !View.Confirm("Chương trình này bán không có lãi (giá khuyến mãi không cao hơn giá vốn).\nVẫn lưu?", Title, "Vẫn lưu", danger: true))
        {
            View.FocusField(Type == PromotionType.ComboPrice ? PromotionField.ComboPrice : PromotionField.Lines);
            return string.Empty;
        }

        var promotions = services.GetRequiredService<IPromotionService>();
        var saved = Detail is { } detail
            ? await promotions.UpdateAsync(detail.Promotion.Id, request)
            : await promotions.CreateAsync(request);
        return saved.IsSuccess ? null : saved.Error.Message;
    });

    /// <summary>The request from what the view holds, or the first field that cannot be read.</summary>
    public (SavePromotionRequest? Request, (PromotionField Field, string Message)? Problem) BuildRequest()
    {
        if (View.StartDate is not { } start)
        {
            return (null, (PromotionField.StartDate, "Chọn ngày bắt đầu."));
        }

        if (View.EndDate is not { } end)
        {
            return (null, (PromotionField.EndDate, "Chọn ngày kết thúc."));
        }

        TimeOnly? from = null;
        TimeOnly? to = null;
        if (View.UseTimeWindow)
        {
            if (!TryParseTime(View.StartTimeText, out from) || from is null)
            {
                return (null, (PromotionField.StartTime, "Nhập giờ bắt đầu, ví dụ 17:00."));
            }

            if (!TryParseTime(View.EndTimeText, out to) || to is null)
            {
                return (null, (PromotionField.EndTime, "Nhập giờ kết thúc, ví dụ 19:00."));
            }
        }

        var items = _lines.Select(l => new PromotionItemInput(l.ProductId, l.Role, l.Role == PromotionItemRole.Discounted ? 1 : l.Quantity, l.Price)).ToList();
        var request = new SavePromotionRequest(
            (View.PromotionName ?? string.Empty).Trim(),
            Type,
            start,
            end,
            items,
            Type == PromotionType.ComboPrice ? View.ComboPrice : null,
            View.Days,
            from,
            to,
            FormInput.Optional(View.Note));
        return (request, null);
    }

    private (int? Index, string Message)? LineProblem()
    {
        if (_lines.Count == 0)
        {
            return (null, Type == PromotionType.BuyXGetY ? "Chọn sản phẩm mua và sản phẩm tặng." : "Chọn ít nhất một sản phẩm cho chương trình khuyến mãi.");
        }

        for (var i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];
            if (!line.ProductActive)
            {
                return (i, $"Dòng {i + 1}: \"{line.ProductName}\" đã ngừng kinh doanh – bỏ dòng này.");
            }

            if (line.Role == PromotionItemRole.Discounted)
            {
                if (line.Price is not > 0)
                {
                    return (i, $"Dòng {i + 1}: nhập giá khuyến mãi cho \"{line.ProductName}\".");
                }

                if (line.NotCheaper)
                {
                    return (i, $"Dòng {i + 1}: giá khuyến mãi của \"{line.ProductName}\" ({Vnd.Format(line.Price.Value)}) phải thấp hơn giá bán hiện tại ({Vnd.Format(line.RegularPrice)}/{line.Unit}).");
                }
            }
            else if (line.Quantity is < 1 or > Promotion.MaxQuantity)
            {
                return (i, $"Dòng {i + 1}: số lượng phải từ 1 đến {Promotion.MaxQuantity}.");
            }
        }

        if (Type == PromotionType.BuyXGetY)
        {
            if (_lines.All(l => l.Role != PromotionItemRole.Buy))
            {
                return (null, "Chọn sản phẩm mua.");
            }

            if (_lines.All(l => l.Role != PromotionItemRole.Gift))
            {
                return (null, "Chọn sản phẩm tặng (hoặc \"Tặng chính sản phẩm này\").");
            }
        }

        return null;
    }

    private string Fail(PromotionField field, string message)
    {
        View.FocusField(field);
        return message;
    }

    private static PromotionField FieldOf(string property) => property switch
    {
        nameof(SavePromotionRequest.StartDate) => PromotionField.StartDate,
        nameof(SavePromotionRequest.EndDate) => PromotionField.EndDate,
        nameof(SavePromotionRequest.Days) => PromotionField.Days,
        nameof(SavePromotionRequest.StartTime) => PromotionField.StartTime,
        nameof(SavePromotionRequest.EndTime) => PromotionField.EndTime,
        nameof(SavePromotionRequest.ComboPrice) => PromotionField.ComboPrice,
        nameof(SavePromotionRequest.Note) => PromotionField.Note,
        nameof(SavePromotionRequest.Name) => PromotionField.Name,
        _ => PromotionField.Lines,
    };

    private IReadOnlyList<ProductListItem> ActiveCatalog() => (_catalog ?? []).Where(p => p.IsActive).ToList();
}
