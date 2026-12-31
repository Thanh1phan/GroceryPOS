using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Inventory;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Presentation.Mvp;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Presentation.Inventory;

/// <summary>The Tồn kho screen as seen by its presenter.</summary>
public interface IInventoryView : IView
{
    /// <summary>Rows of the "Tồn kho" tab (already filtered by "Hiện SP ngừng kinh doanh").</summary>
    void ShowStock(IReadOnlyList<StockItem> items);

    /// <summary>Rows of the "Sắp hết hàng" tab; the tab badge shows their count.</summary>
    void ShowLowStock(IReadOnlyList<LowStockRow> rows);

    void ShowSummary(InventorySummary summary);

    /// <summary>Rows of the "Sắp hết hạn" tab (earliest expiry first) and the line above them; the badge shows the count.</summary>
    void ShowExpiring(IReadOnlyList<ExpiringLotItem> lots, string summary, Tone summaryTone);

    /// <summary>Opens Hủy hàng hết hạn for one lot; the saved write-off, or null when cancelled.</summary>
    LotWriteOffResult? OpenLotWriteOff(ExpiringLotItem lot);

    /// <summary>Opens Điều chỉnh tồn kho for <paramref name="product"/>; the saved adjustment, or null when cancelled.</summary>
    StockAdjustmentResult? OpenAdjustment(StockItem product);

    /// <summary>Opens Kiểm kê kho over <paramref name="catalog"/>; true when a count was saved.</summary>
    bool OpenStockCount(IReadOnlyList<StockItem> catalog);

    /// <summary>Opens Thẻ kho (stock ledger) of one product.</summary>
    void OpenStockCard(int productId);

    void ToastWarning(string message, string? title = null);
}

/// <summary>
/// Tồn kho screen logic: loads the stock list and low-stock alerts together ("latest wins"), computes the KPI cards,
/// filters stopped products, and runs the Điều chỉnh (F6) / Thẻ kho (F7) / Kiểm kê (F8) flows with their feedback.
/// </summary>
public sealed class InventoryPresenter : Presenter<IInventoryView>
{
    public const string Title = "Tồn kho";

    private IReadOnlyList<StockItem> _stock = [];
    private long _loadVersion;

    public InventoryPresenter(IServiceScopeFactory scopeFactory, ICurrentUser currentUser)
        : base(scopeFactory)
    {
        ArgumentNullException.ThrowIfNull(currentUser);
        CanAdjust = currentUser.HasPermission(Permissions.InventoryAdjust);
    }

    /// <summary>Điều chỉnh and Kiểm kê need <c>inventory.adjust</c>; the lists and Thẻ kho are open to anyone on the screen.</summary>
    public bool CanAdjust { get; }

    /// <summary>Every product of the last successful load, stopped ones included.</summary>
    public IReadOnlyList<StockItem> Stock => _stock;

    public IReadOnlyList<LowStockRow> LowStock { get; private set; } = [];

    public InventorySummary Summary { get; private set; } = InventorySummary.Empty;

    /// <summary>Lots expired or expiring within the warning window, from the last load.</summary>
    public ExpiryOverview Expiry { get; private set; } = ExpiryOverview.Empty;

    public bool ShowInactive { get; private set; }

    /// <summary>Color of a "Trạng thái" cell (both tabs use the same status names).</summary>
    public static Tone StatusTone(string? status) => status switch
    {
        "Hết hàng" or "Tồn âm" => Tone.Danger,
        "Sắp hết" => Tone.Warning,
        "Ngừng kinh doanh" => Tone.Muted,
        _ => Tone.Normal,
    };

    public bool CanAdjustSelection(int? productId) => CanAdjust && productId is not null;

    /// <summary>Color of a "Trạng thái" cell on the "Sắp hết hạn" tab.</summary>
    public static Tone ExpiryTone(string? status) => status switch
    {
        ExpiringLotItem.ExpiredStatus or ExpiringLotItem.ExpiresTodayStatus => Tone.Danger,
        ExpiringLotItem.ExpiringStatus => Tone.Warning,
        _ => Tone.Normal,
    };

    /// <summary>"Hủy lô" is on for an expired (or expiring today) lot when the user may adjust stock.</summary>
    public bool CanWriteOff(ExpiringLotItem? lot) => CanAdjust && lot is { CanWriteOff: true };

    /// <summary>"Hủy tất cả lô hết hạn" is on when the user may adjust stock and some lot is past its date.</summary>
    public bool CanWriteOffAllExpired => CanAdjust && Expiry.ExpiredCount > 0;

    /// <summary>The line above the "Sắp hết hạn" grid.</summary>
    public static (string Text, Tone Tone) ExpirySummary(ExpiryOverview overview)
    {
        ArgumentNullException.ThrowIfNull(overview);
        var window = $"trong {overview.WarningDays} ngày tới (đổi số ngày ở Cấu hình → Bán hàng)";
        if (overview.Lots.Count == 0)
        {
            return ($"Không có lô nào hết hạn {window}.", Tone.Success);
        }

        var parts = new List<string>();
        if (overview.ExpiredCount > 0)
        {
            parts.Add($"{overview.ExpiredCount:#,0} lô đã hết hạn – giá vốn {Vnd.Format(overview.ExpiredValue)}, cần hủy");
        }

        if (overview.ExpiringCount > 0)
        {
            parts.Add($"{overview.ExpiringCount:#,0} lô hết hạn {window} – giá vốn {Vnd.Format(overview.ExpiringValue)}, nên bán trước");
        }

        return (string.Join(" · ", parts), overview.ExpiredCount > 0 ? Tone.Danger : Tone.Warning);
    }

    public static bool CanShowCard(int? productId) => productId is not null;

    /// <summary>Products shown on the "Tồn kho" tab.</summary>
    public IReadOnlyList<StockItem> VisibleStock => ShowInactive ? _stock : _stock.Where(i => i.IsActive).ToList();

    public void SetShowInactive(bool showInactive)
    {
        if (ShowInactive == showInactive)
        {
            return;
        }

        ShowInactive = showInactive;
        if (ViewAlive)
        {
            View.ShowStock(VisibleStock);
        }
    }

    /// <summary>
    /// Loads stock and alerts in one scope and pushes them to the view. A failed stock list keeps what the view
    /// had; failed alerts still show the stock (with an error toast). A load overtaken by a newer one is dropped.
    /// </summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        var version = ++_loadVersion;
        var (stock, low, expiring) = await UseAsync<IInventoryService, (Result<IReadOnlyList<StockItem>>, Result<IReadOnlyList<LowStockItem>>, Result<ExpiryOverview>)>(
            async inventory => (
                await inventory.GetStockListAsync(cancellationToken),
                await inventory.GetLowStockAsync(cancellationToken),
                await inventory.GetExpiringAsync(cancellationToken)));
        if (version != _loadVersion || !ViewAlive)
        {
            return;
        }

        if (stock.IsFailure)
        {
            View.ToastError(stock.Error.Message, Title);
            return;
        }

        if (low.IsFailure)
        {
            View.ToastError($"Không tải được cảnh báo sắp hết hàng: {low.Error.Message}", Title);
        }

        if (expiring.IsFailure)
        {
            View.ToastError($"Không tải được danh sách sắp hết hạn: {expiring.Error.Message}", Title);
        }

        _stock = stock.Value;
        LowStock = low.IsSuccess ? low.Value.Select(LowStockRow.From).ToList() : [];
        Summary = InventorySummary.From(_stock, LowStock);
        Expiry = expiring.IsSuccess ? expiring.Value : ExpiryOverview.Empty;
        View.ShowStock(VisibleStock);
        View.ShowLowStock(LowStock);
        View.ShowSummary(Summary);
        var (text, tone) = expiring.IsSuccess ? ExpirySummary(Expiry) : ("Không tải được danh sách sắp hết hạn. Bấm Làm mới để thử lại.", Tone.Danger);
        View.ShowExpiring(Expiry.Lots, text, tone);
    }

    /// <summary>Hủy hàng hết hạn for one lot of the "Sắp hết hạn" tab; toast, then reload.</summary>
    public async Task WriteOffAsync(int? lotId)
    {
        if (!CanAdjust)
        {
            View.ShowWarning("Bạn không có quyền hủy hàng hết hạn.", Title);
            return;
        }

        if (lotId is not { } id || Expiry.Lots.FirstOrDefault(l => l.LotId == id) is not { } lot)
        {
            return;
        }

        if (!lot.CanWriteOff)
        {
            View.ShowWarning($"{lot.LotDisplay} còn hạn – chỉ hủy được lô đã hết hạn hoặc hết hạn hôm nay.", Title);
            return;
        }

        if (View.OpenLotWriteOff(lot) is not { } done || !ViewAlive)
        {
            return;
        }

        View.ToastSuccess(WrittenOffMessage(done), Title);
        await LoadAsync();
    }

    /// <summary>Writes off every lot past its date in full (asks first, in red); lots expiring today are left to sell.</summary>
    public async Task WriteOffAllExpiredAsync()
    {
        if (!CanAdjust)
        {
            View.ShowWarning("Bạn không có quyền hủy hàng hết hạn.", Title);
            return;
        }

        var expired = Expiry.Expired;
        if (expired.Count == 0)
        {
            View.ShowInfo("Không có lô nào đã hết hạn.", Title);
            return;
        }

        var products = expired.Select(l => l.ProductId).Distinct().Count();
        var question = $"Hủy toàn bộ {expired.Count:#,0} lô đã hết hạn của {products:#,0} sản phẩm?\n"
            + $"Giá vốn hàng hủy: {Vnd.Format(expired.Sum(l => l.CostValue))}. Tồn kho giảm đúng số lượng còn lại của từng lô "
            + "(lý do \"Hết hạn sử dụng\"); không hoàn tác được.\n\nHãy chắc chắn đã bỏ hàng khỏi kệ.";
        if (!View.Confirm(question, "Hủy hàng hết hạn", "Hủy tất cả", danger: true))
        {
            return;
        }

        var request = new LotWriteOffRequest(
            expired.Select(l => new LotWriteOffLine(l.LotId, l.Quantity)).ToList(), "Hủy toàn bộ hàng hết hạn");
        var result = await UseAsync<IInventoryService, Result<LotWriteOffResult>>(inventory => inventory.WriteOffLotsAsync(request));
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
            View.ToastSuccess(WrittenOffMessage(result.Value), Title);
        }

        await LoadAsync();
    }

    /// <summary>"Đã hủy 3 lô hết hạn – giá vốn 120.000 ₫." / "Đã hủy 2 hộp Sữa tươi (Lô L1 · HSD …) – giá vốn 14.000 ₫."</summary>
    public static string WrittenOffMessage(LotWriteOffResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Lines.Count == 1)
        {
            var line = result.Lines[0];
            return $"Đã hủy {StockCountSheet.FormatQty(line.Quantity)} {line.Unit} {line.ProductName} ({line.LotDisplay}) – giá vốn {Vnd.Format(result.TotalValue)}.";
        }

        return $"Đã hủy {result.Lines.Count:#,0} lô hết hạn – giá vốn {Vnd.Format(result.TotalValue)}.";
    }

    public void ShowCard(int? productId)
    {
        if (productId is { } id)
        {
            View.OpenStockCard(id);
        }
    }

    /// <summary>Adjusts the selected product, confirms with a toast (a warning when it ends under the minimum), reloads.</summary>
    public async Task AdjustAsync(int? productId)
    {
        if (!CanAdjust)
        {
            View.ShowWarning("Bạn không có quyền điều chỉnh tồn kho.", Title);
            return;
        }

        if (productId is not { } id)
        {
            return;
        }

        if (_stock.FirstOrDefault(i => i.ProductId == id) is not { } product)
        {
            View.ShowWarning("Sản phẩm không còn trong danh sách tồn kho. Hãy làm mới (F5) rồi thử lại.", Title);
            return;
        }

        if (View.OpenAdjustment(product) is not { } adjusted || !ViewAlive)
        {
            return;
        }

        var message = AdjustedMessage(adjusted, product.Unit);
        if (adjusted.IsLowStock)
        {
            View.ToastWarning($"{message} Sản phẩm đang dưới định mức tồn kho.", Title);
        }
        else
        {
            View.ToastSuccess(message, Title);
        }

        await LoadAsync();
    }

    /// <summary>Opens Kiểm kê kho over the products in business; reloads after a saved count.</summary>
    public async Task CountAsync()
    {
        if (!CanAdjust)
        {
            View.ShowWarning("Bạn không có quyền kiểm kê kho.", Title);
            return;
        }

        if (View.OpenStockCount(_stock) && ViewAlive)
        {
            await LoadAsync();
        }
    }

    /// <summary>"Đã điều chỉnh SP001 – Sữa: −2 → tồn 10 hộp." (the toast after a saved adjustment).</summary>
    public static string AdjustedMessage(StockAdjustmentResult adjusted, string unit)
    {
        ArgumentNullException.ThrowIfNull(adjusted);
        var sign = adjusted.Quantity >= 0 ? "+" : "−";
        return $"Đã điều chỉnh {adjusted.ProductCode} – {adjusted.ProductName}: {sign}{StockCountSheet.FormatQty(Math.Abs(adjusted.Quantity))} → tồn {StockCountSheet.FormatQty(adjusted.BalanceAfter)} {unit}.";
    }
}
