using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Inventory;
using GroceryPOS.Application.Partners;
using GroceryPOS.Application.Purchasing;
using GroceryPOS.Application.Sales;
using GroceryPOS.Domain.Purchasing;
using GroceryPOS.Presentation.Mvp;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Presentation.Purchasing;

/// <summary>Which box of the line editor a line error belongs to.</summary>
public enum GoodsReceiptLineField
{
    Quantity,
    UnitCost,
    Discount,
    NewSellPrice,
    LotNumber,
    ExpiryDate,
}

/// <summary>
/// What the line editor boxes hold (half-typed values already committed). <see cref="ExpiryText"/> is the hạn sử dụng as
/// typed (read by <see cref="ExpiryDateText"/>).
/// </summary>
public sealed record GoodsReceiptLineEdit(
    decimal Quantity, decimal UnitCost, decimal Discount, decimal? NewSellPrice, string? LotNumber = null, string? ExpiryText = null);

/// <summary>A supplier in the editor's drop-down.</summary>
public sealed record GoodsReceiptSupplierOption(int Id, string Display);

/// <summary>The Phiếu nhập hàng editor as seen by its presenter.</summary>
public interface IGoodsReceiptEditorView : IView
{
    /// <summary>The line selected in the grid.</summary>
    GoodsReceiptDraftLine? SelectedLine { get; }

    /// <summary>Redraws the heading, supplier, invoice number, note and supplier line.</summary>
    void RenderHeader();

    /// <summary>Refills the grid (selecting <paramref name="select"/> or keeping the selection), the line editor and the totals.</summary>
    void RenderLines(GoodsReceiptDraftLine? select = null);

    /// <summary>Redraws totals, debt, status line, heading and buttons (the draft changed).</summary>
    void RenderTotals();

    /// <summary>Commits the line editor boxes, clears their errors and returns what they hold.</summary>
    GoodsReceiptLineEdit ReadLineInput();

    void ShowLineError(GoodsReceiptLineField field, string message);

    /// <summary>The message line under the scan box.</summary>
    void ShowMessage(string message, Tone tone);

    /// <summary>Audible error for a failed scan.</summary>
    void Beep();

    /// <summary>Empties (optionally) and focuses the scan box.</summary>
    void FocusScan(bool clear);

    /// <summary>Focuses the quantity box of the selected line.</summary>
    void FocusLineEditor();

    /// <summary>Moves to the next box of the line editor (scan box after the last one).</summary>
    void FocusNextLineField();

    /// <summary>The product search (F3); null when the user backed out.</summary>
    StockItem? PickProduct(IReadOnlyList<StockItem> catalog, string search);

    /// <summary>Disables Lưu / Hoàn thành and shows the wait cursor while saving.</summary>
    void SetBusy(bool busy);

    void ShowCompletion(GoodsReceiptCompletion completion, string supplierName);

    /// <summary>Closes the editor as saved (the list reloads), without asking to save.</summary>
    void CloseEditor();
}

/// <summary>
/// Phiếu nhập hàng editor logic over <see cref="GoodsReceiptDraft"/>: supplier and references, scan (<c>24*mã</c>),
/// F3 search and F4 reorder suggestions, the line editor with its preview, receipt discount, amount paid and debt,
/// Ctrl+S save and F9 post. The editor can stay open for a long time while the store keeps selling, so before the
/// "Hoàn thành" confirmation the products are re-read: a changed cost or shelf price (or a product stopped) is shown
/// for review instead of being posted on old figures, a stock change just refreshes the preview. A draft that was
/// completed or cancelled on another machine meanwhile is reported and the editor closes instead of failing on
/// every save.
/// </summary>
public sealed class GoodsReceiptEditorPresenter : Presenter<IGoodsReceiptEditorView>
{
    public const string Title = "Phiếu nhập hàng";

    private GoodsReceiptDraft? _draft;
    private IReadOnlyList<SupplierDto> _suppliers = [];

    private readonly TimeProvider _clock;
    private readonly TimeSpan _storeOffset;

    public GoodsReceiptEditorPresenter(IServiceScopeFactory scopeFactory, TimeProvider? clock = null)
        : base(scopeFactory)
    {
        _clock = clock ?? TimeProvider.System;
        using var scope = scopeFactory.CreateScope();
        _storeOffset = (scope.ServiceProvider.GetService<SalesOptions>() ?? SalesOptions.Default).StoreUtcOffset;
    }

    /// <summary>The store's date: a hạn sử dụng before it is refused.</summary>
    public DateOnly Today => StoreCalendar.DateOf(_clock.GetUtcNow(), _storeOffset);

    public GoodsReceiptDraft Draft => _draft ?? throw new InvalidOperationException("Call For(draft, suppliers) before using the presenter.");

    /// <summary>Suppliers offered: active ones plus the draft's own (so an inactive one can be changed).</summary>
    public IReadOnlyList<SupplierDto> Suppliers => _suppliers;

    public IReadOnlyList<GoodsReceiptSupplierOption> SupplierOptions =>
        _suppliers.Select(s => new GoodsReceiptSupplierOption(s.Id, $"{s.Code} – {s.Name}")).ToList();

    /// <summary>The draft was saved at least once, or changed elsewhere (the list should reload).</summary>
    public bool Saved { get; private set; }

    public bool Busy { get; private set; }

    /// <summary>The draft was completed or cancelled on another machine; nothing here can be saved any more.</summary>
    public bool ClosedElsewhere { get; private set; }

    public GoodsReceiptEditorPresenter For(GoodsReceiptDraft draft, IReadOnlyList<SupplierDto> suppliers)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(suppliers);
        if (_draft is not null)
        {
            _draft.Changed -= OnDraftChanged;
        }

        _draft = draft;
        _suppliers = suppliers.Where(s => s.IsActive || s.Id == draft.SupplierId).ToList();
        _draft.Changed += OnDraftChanged;
        Saved = Busy = ClosedElsewhere = false;
        return this;
    }

    // ---- Texts ------------------------------------------------------------------------------------------

    public string WindowTitle => Draft.Code is { } code ? $"Phiếu nhập {code}" : "Phiếu nhập hàng mới";

    public string Heading =>
        (Draft.Code is { } code ? $"Phiếu nhập {code} · Phiếu tạm" : "Phiếu nhập hàng mới") + (Draft.IsDirty ? " *" : string.Empty);

    public string HintText =>
        "Giá nhập mặc định là giá NCC tính lần trước (theo từng đơn vị), chưa có thì giá vốn hiện tại; sửa ở khung bên phải. Quét mã thùng hoặc Ctrl+U để nhập theo thùng / lốc; Ctrl+H ghi hạn sử dụng (và số lô) của dòng. Tồn kho chỉ tăng khi hoàn thành phiếu.";

    public string NewPriceCaption => Draft.CanChangePrices ? "Giá bán mới (để trống = giữ nguyên)" : "Giá bán mới (cần quyền đổi giá)";

    public SupplierDto? Supplier => _suppliers.FirstOrDefault(s => s.Id == Draft.SupplierId);

    public string SupplierInfo => Supplier is not { } supplier
        ? "Chọn nhà cung cấp giao hàng (gõ để lọc theo mã hoặc tên)."
        : $"{supplier.Name}{(supplier.Phone is { } phone ? $" · {phone}" : string.Empty)} · công nợ hiện tại {Vnd.Format(supplier.DebtBalance)}"
          + (supplier.IsActive ? string.Empty : " · ĐÃ NGỪNG GIAO DỊCH");

    public static string LineTitle(GoodsReceiptDraftLine? line) =>
        line is null ? "Chọn một dòng để sửa" : $"{line.ProductCode} – {line.ProductName}";

    public static string LineInfo(GoodsReceiptDraftLine? line)
    {
        if (line is null)
        {
            return string.Empty;
        }

        var info = $"Tồn {GoodsReceiptDraft.FormatQty(line.StockBefore)} {line.BaseUnit} · giá vốn {Vnd.Format(line.CurrentCost)} / {line.BaseUnit}\n"
            + $"Giá bán hiện tại {Vnd.Format(line.CurrentSellPrice)} / {line.BaseUnit}";
        if (line.IsUnitStale)
        {
            return info + "\n" + GoodsReceiptDraft.StaleUnitMessage(line);
        }

        if (LastPurchaseText(line) is { } last)
        {
            info += "\n" + last;
        }

        if (line.IsPack)
        {
            return info + $"\nNhập theo {line.UnitDisplay} · giá vốn {Vnd.Format(line.CurrentUnitCost)} / {line.Unit} (Ctrl+U đổi)";
        }

        return line.Product.PackUnits.Count > 0
            ? info + $"\nCó thể nhập theo {string.Join(", ", line.Product.PackUnits.Select(p => $"{p.Name} ({p.Factor})"))} – Ctrl+U"
            : info;
    }

    /// <summary>
    /// "NCC lần trước: 235.000 ₫ / thùng (PN261210-0003) · giá này +4,3%" – the supplier's last price for the line's
    /// unit and how the price on the line compares; null when the supplier has no recent price for it.
    /// </summary>
    public static string? LastPurchaseText(GoodsReceiptDraftLine? line)
    {
        if (line?.LastPurchase is not { } last)
        {
            return null;
        }

        var text = $"NCC lần trước: {Vnd.Format(last.UnitCost)} / {line.Unit} ({last.ReceiptCode})";
        return line.LastPurchaseChangePercent is { } pct and not 0
            ? text + $" · giá này {(pct > 0 ? "+" : string.Empty)}{pct.ToString("0.#", Vnd.Culture)}%"
            : text;
    }

    /// <summary>Caption of the cost box: the price is per unit received ("Giá nhập / thùng (chưa CK)").</summary>
    public static string CostCaption(GoodsReceiptDraftLine? line) =>
        line is null ? "Giá nhập / đơn vị (chưa CK)" : $"Giá nhập / {line.Unit} (chưa CK)";

    /// <summary>Caption of the new shelf price box: always the base unit's price.</summary>
    public string NewPriceCaptionFor(GoodsReceiptDraftLine? line) =>
        line is { IsPack: true } ? $"{NewPriceCaption} – giá 1 {line.BaseUnit}" : NewPriceCaption;

    /// <summary>Đổi đơn vị (Ctrl+U) makes sense: the product has packs, or the line is still in one.</summary>
    public static bool CanChangeUnit(GoodsReceiptDraftLine? line) =>
        line is not null && (line.IsPack || line.Product.PackUnits.Count > 0);

    /// <summary>Landed cost, new average cost and margin of a line: red below cost, amber on a cost jump.</summary>
    public static (string Text, Tone Tone) LinePreview(GoodsReceiptDraftLine? line)
    {
        if (line is null)
        {
            return (string.Empty, Tone.Muted);
        }

        var change = line.CostChangePercent is { } pct ? $" ({(pct > 0 ? "+" : string.Empty)}{pct.ToString("0.#", Vnd.Culture)}%)" : string.Empty;
        var margin = line.MarginPercent is { } m ? $"{m.ToString("0.#", Vnd.Culture)}%" : "–";
        var landed = line.IsPack
            ? $"{Vnd.Format(line.EffectiveUnitCost)} / {line.Unit} = {Vnd.Format(line.EffectiveBaseUnitCost)} / {line.BaseUnit}"
            : Vnd.Format(line.EffectiveUnitCost);
        var inBase = line.IsPack ? $" (+{GoodsReceiptDraft.FormatQty(line.BaseQuantity)})" : string.Empty;
        var text =
            $"Giá nhập thực tế: {landed}{change}\n"
            + $"Giá vốn sau nhập: {Vnd.Format(line.NewAverageCost)} · tồn sau {GoodsReceiptDraft.FormatQty(line.StockAfter)} {line.BaseUnit}{inBase}\n"
            + $"Giá bán {Vnd.Format(line.SellPriceAfter)} · lãi gộp {margin}";
        var tone = line.IsBelowCost ? Tone.Danger
            : line.CostChangePercent >= GoodsReceiptDraft.CostJumpPercent ? Tone.Warning
            : Tone.Muted;
        return (text, tone);
    }

    /// <summary>Colour of a grid cell (by bound property name); <see cref="Tone.Normal"/> keeps the default.</summary>
    public static Tone CellTone(GoodsReceiptDraftLine line, string property)
    {
        ArgumentNullException.ThrowIfNull(line);
        switch (property)
        {
            case nameof(GoodsReceiptDraftLine.StatusName):
            case nameof(GoodsReceiptDraftLine.MarginPercent):
            case nameof(GoodsReceiptDraftLine.NewAverageCost):
                if (line.IsBelowCost || !line.Product.IsActive)
                {
                    return Tone.Danger;
                }

                return property != nameof(GoodsReceiptDraftLine.MarginPercent) && line.CostChangePercent >= GoodsReceiptDraft.CostJumpPercent
                    ? Tone.Warning
                    : Tone.Normal;
            case nameof(GoodsReceiptDraftLine.UnitCost) when line.LastPurchaseChangePercent is { } pct and not 0:
                return pct > 0 ? Tone.Warning : Tone.Info;
            case nameof(GoodsReceiptDraftLine.SellPriceAfter) when line.NewSellPrice is { } price && price != line.CurrentSellPrice:
                return Tone.Info;
            default:
                return Tone.Normal;
        }
    }

    public string AmountsText =>
        $"{Draft.Lines.Count} SP · SL {GoodsReceiptDraft.FormatQty(Draft.TotalQuantity)} · tiền hàng {Vnd.Format(Draft.Subtotal)}"
        + (Draft.LineDiscountTotal > 0 ? $" (đã CK dòng {Vnd.Format(Draft.LineDiscountTotal)})" : string.Empty);

    public string TotalText => $"Tổng {Vnd.Format(Draft.Total)}";

    public (string Text, Tone Tone) DebtLine =>
        ($"Ghi nợ NCC: {Vnd.Format(Draft.DebtAmount)}", Draft.DebtAmount > 0 ? Tone.Warning : Tone.Muted);

    /// <summary>The line above the buttons: what blocks saving, the warnings, or whether there is something to save.</summary>
    public (string Text, Tone Tone) Status
    {
        get
        {
            if (ClosedElsewhere)
            {
                return ("Phiếu này đã được xử lý ở máy khác.", Tone.Danger);
            }

            if (Draft.Blocker is { } blocker)
            {
                return (blocker, Draft.Lines.Count == 0 || Draft.SupplierId is null ? Tone.Muted : Tone.Danger);
            }

            if (Draft.Warnings is { Count: > 0 } warnings)
            {
                return (string.Join("\n", warnings.Take(2)), Tone.Warning);
            }

            return Draft.IsDirty ? ("Có thay đổi chưa lưu.", Tone.Muted) : ("Sẵn sàng hoàn thành nhập kho.", Tone.Success);
        }
    }

    /// <summary>Lưu / Hoàn thành are enabled.</summary>
    public bool CanSave => !Busy && !ClosedElsewhere && Draft.CanSave;

    /// <summary>Closing the editor should offer to save the draft first.</summary>
    public bool ShouldAskToSaveOnClose => !Busy && !ClosedElsewhere && Draft.IsDirty && Draft.Lines.Count > 0;

    /// <summary>The line editor field a <see cref="GoodsReceiptDraft.UpdateLine"/> error belongs to.</summary>
    public static GoodsReceiptLineField FieldFor(string message) =>
        message.Contains("Số lượng", StringComparison.Ordinal) ? GoodsReceiptLineField.Quantity
        : message.Contains("Chiết khấu", StringComparison.Ordinal) ? GoodsReceiptLineField.Discount
        : message.Contains("giá bán", StringComparison.OrdinalIgnoreCase) ? GoodsReceiptLineField.NewSellPrice
        : GoodsReceiptLineField.UnitCost;

    // ---- Header -----------------------------------------------------------------------------------------

    /// <summary>Chooses the supplier and pre-fills its last prices on the lines whose price was not typed.</summary>
    public async Task SetSupplierAsync(int? supplierId)
    {
        var before = Draft.SupplierId;
        Draft.SetSupplier(supplierId);
        if (Draft.SupplierId != before)
        {
            View.RenderLines();
            await LoadSupplierPricesAsync();
        }
    }

    /// <summary>
    /// Reads the chosen supplier's last prices (on opening the editor and after choosing a supplier). A failure only
    /// costs the pre-filled prices: the lines keep the current cost and the user is told why.
    /// </summary>
    public async Task LoadSupplierPricesAsync()
    {
        if (Draft.SupplierId is not { } supplierId)
        {
            return;
        }

        var result = await UseAsync<IGoodsReceiptService, Result<IReadOnlyList<SupplierPrice>>>(s => s.GetSupplierPricesAsync(supplierId));
        if (!ViewAlive || Draft.SupplierId != supplierId)
        {
            return;
        }

        if (result.IsFailure)
        {
            View.ShowMessage($"Không tải được giá nhập lần trước của NCC: {result.Error.Message}", Tone.Warning);
            return;
        }

        var changed = Draft.SetSupplierPrices(supplierId, result.Value);
        View.RenderLines();
        if (changed > 0)
        {
            View.ShowMessage(
                $"Đã điền giá nhập lần trước của {Supplier?.Name} cho {changed} dòng – đối chiếu lại với hóa đơn của NCC.", Tone.Muted);
        }
    }

    public void SetReference(string? supplierInvoiceNo, string? note) => Draft.SetReference(supplierInvoiceNo, note);

    public void SetDiscount(decimal amount) => Draft.SetDiscount(amount);

    public void SetPaidAmount(decimal amount) => Draft.SetPaidAmount(amount);

    public void SetPayInFull(bool payInFull) => Draft.SetPayInFull(payInFull);

    // ---- Lines ------------------------------------------------------------------------------------------

    /// <summary>Scan box Enter: adds the product or increases its line; an unknown code beeps and stays reported.</summary>
    public void Scan(string? text)
    {
        var result = Draft.Scan(text);
        switch (result.Outcome)
        {
            case GoodsReceiptScanOutcome.Empty:
                return;
            case GoodsReceiptScanOutcome.NotFound:
            case GoodsReceiptScanOutcome.Inactive:
                View.Beep();
                View.ShowMessage(result.Message, Tone.Danger);
                break;
            case GoodsReceiptScanOutcome.UnitMismatch:
                View.Beep();
                View.ShowMessage(result.Message, Tone.Warning);
                View.RenderLines(result.Line);
                break;
            default:
                View.ShowMessage(result.Message, Tone.Muted);
                View.RenderLines(result.Line);
                break;
        }

        View.FocusScan(clear: true);
    }

    /// <summary>Tìm SP (F3): pick from the catalog, add it (or one more) and go to its quantity.</summary>
    public void PickProduct(string? search)
    {
        if (View.PickProduct(Draft.Catalog, search ?? string.Empty) is not { } product)
        {
            return;
        }

        var existed = Draft.Find(product.ProductId) is not null;
        var added = Draft.Add(product.ProductId);
        if (added.IsFailure)
        {
            View.ShowMessage(added.Error.Message, Tone.Danger);
            return;
        }

        View.FocusScan(clear: true);
        View.ShowMessage(
            existed ? $"{product.ProductName}: tăng thêm 1 {product.Unit}." : $"Đã thêm {product.ProductName}. Nhập số lượng và giá nhập.",
            Tone.Muted);
        View.RenderLines(added.Value);
        View.FocusLineEditor();
    }

    /// <summary>Thêm hàng sắp hết (F4): adds the low-stock products not on the receipt yet.</summary>
    public async Task AddSuggestionsAsync()
    {
        var result = await UseAsync<IGoodsReceiptService, Result<IReadOnlyList<ReorderSuggestion>>>(s => s.SuggestReorderAsync());
        if (!ViewAlive)
        {
            return;
        }

        if (result.IsFailure)
        {
            View.ShowMessage(result.Error.Message, Tone.Danger);
            return;
        }

        var added = Draft.AddSuggestions(result.Value);
        View.ShowMessage(
            result.Value.Count == 0 ? "Không có sản phẩm nào dưới định mức tồn kho."
            : added == 0 ? "Các sản phẩm sắp hết đã có trong phiếu."
            : $"Đã thêm {added} sản phẩm sắp hết với số lượng đề xuất (bù lên 2× định mức) – kiểm tra lại theo hàng NCC giao.",
            Tone.Muted);
        View.RenderLines();
    }

    /// <summary>Ghi dòng (Enter): applies the line editor; a rejected value is shown on its box and nothing changes.</summary>
    public bool ApplyLine(bool backToScan)
    {
        if (View.SelectedLine is not { } line)
        {
            return false;
        }

        var input = View.ReadLineInput();

        // Lot and expiry are checked first so a rejected value leaves the whole line as it was.
        if (!ExpiryDateText.TryParse(input.ExpiryText, out var expiry))
        {
            View.ShowLineError(GoodsReceiptLineField.ExpiryDate, ExpiryDateText.Hint);
            return false;
        }

        if (GoodsReceiptDraft.CheckLot(line.ProductName, input.LotNumber, expiry, Today) is { } lotError)
        {
            var field = lotError.Message.Contains("Số lô", StringComparison.Ordinal) ? GoodsReceiptLineField.LotNumber : GoodsReceiptLineField.ExpiryDate;
            View.ShowLineError(field, lotError.Message);
            return false;
        }

        var result = Draft.UpdateLine(line.ProductId, input.Quantity, input.UnitCost, input.Discount, input.NewSellPrice);
        if (result.IsFailure)
        {
            View.ShowLineError(FieldFor(result.Error.Message), result.Error.Message);
            return false;
        }

        Draft.SetLot(line.ProductId, input.LotNumber, expiry, Today);

        View.RenderLines(line);
        if (backToScan)
        {
            View.FocusScan(clear: false);
        }
        else
        {
            View.FocusNextLineField();
        }

        return true;
    }

    /// <summary>
    /// Đổi đơn vị (Ctrl+U): receives the selected line in the next larger pack (lon → lốc → thùng → lon); the
    /// quantity stays and the price follows the pack. A product without packs says where to add them.
    /// </summary>
    public void ChangeUnit()
    {
        if (View.SelectedLine is not { } line)
        {
            View.ShowMessage("Chọn một dòng trong phiếu để đổi đơn vị nhập.", Tone.Muted);
            return;
        }

        if (!CanChangeUnit(line))
        {
            View.ShowMessage(
                $"\"{line.ProductName}\" chưa có đơn vị quy đổi – thêm thùng / lốc ở Sản phẩm › Đơn vị quy đổi.", Tone.Muted);
            return;
        }

        var hadDiscount = line.DiscountAmount > 0;
        var result = Draft.NextUnit(line.ProductId);
        if (result.IsFailure)
        {
            View.ShowMessage(result.Error.Message, Tone.Danger);
            return;
        }

        var changed = result.Value;
        var dropped = hadDiscount && changed.DiscountAmount == 0 ? " Chiết khấu dòng lớn hơn thành tiền mới nên đã bỏ." : string.Empty;
        View.ShowMessage(
            $"{changed.ProductName}: nhập theo {changed.UnitDisplay} · SL {GoodsReceiptDraft.FormatQty(changed.Quantity)} {changed.Unit}"
            + $" × {Vnd.Format(changed.UnitCost)} – kiểm tra lại số lượng và giá nhập.{dropped}",
            dropped.Length > 0 ? Tone.Warning : Tone.Muted);
        View.RenderLines(changed);
        View.FocusLineEditor();
    }

    /// <summary>Bỏ dòng (Del).</summary>
    public void RemoveSelected()
    {
        if (View.SelectedLine is { } line && Draft.Remove(line.ProductId))
        {
            View.ShowMessage($"Đã bỏ {line.ProductName} khỏi phiếu.", Tone.Muted);
            View.RenderLines();
        }
    }

    // ---- Save / complete --------------------------------------------------------------------------------

    /// <summary>Lưu phiếu tạm (Ctrl+S): true when the draft is saved.</summary>
    public async Task<bool> SaveAsync(bool showMessage = true)
    {
        if (Busy || ClosedElsewhere)
        {
            return false;
        }

        var request = Draft.BuildRequest();
        if (request.IsFailure)
        {
            View.ShowMessage(request.Error.Message, Tone.Danger);
            return false;
        }

        SetBusy(true);
        Result<GoodsReceiptDto> result;
        try
        {
            result = await UseAsync<IGoodsReceiptService, Result<GoodsReceiptDto>>(s => s.SaveDraftAsync(request.Value));
        }
        finally
        {
            SetBusy(false);
        }

        if (!ViewAlive)
        {
            return false;
        }

        if (result.IsFailure)
        {
            if (!await ReportIfClosedElsewhereAsync(result.Error))
            {
                View.ShowMessage(result.Error.Message, Tone.Danger);
            }

            return false;
        }

        Draft.MarkSaved(result.Value);
        Saved = true;
        if (showMessage)
        {
            View.ShowMessage($"Đã lưu phiếu tạm {result.Value.Code}. Tồn kho chưa thay đổi cho tới khi hoàn thành phiếu.", Tone.Muted);
        }

        return true;
    }

    /// <summary>"Lưu phiếu tạm trước khi đóng?" → Có: saves and closes; stays open when the save fails.</summary>
    public async Task SaveAndCloseAsync()
    {
        if (await SaveAsync(showMessage: false) && ViewAlive)
        {
            View.CloseEditor();
        }
    }

    /// <summary>
    /// Hoàn thành nhập kho (F9): re-reads the products, asks for confirmation, saves pending changes and posts
    /// the receipt, then shows the completion summary and closes.
    /// </summary>
    public async Task CompleteAsync()
    {
        if (Busy || ClosedElsewhere)
        {
            return;
        }

        if (Draft.Blocker is { } blocker)
        {
            View.ShowMessage(blocker, Tone.Danger);
            return;
        }

        SetBusy(true);
        Result<IReadOnlyList<StockItem>> catalog;
        try
        {
            catalog = await UseAsync<IInventoryService, Result<IReadOnlyList<StockItem>>>(s => s.GetStockListAsync());
        }
        finally
        {
            SetBusy(false);
        }

        if (!ViewAlive)
        {
            return;
        }

        var stockNote = string.Empty;
        if (catalog.IsSuccess)
        {
            // When the products cannot be re-read the service still checks everything on posting.
            var refresh = Draft.RefreshCatalog(catalog.Value);
            if (refresh.NeedsReview || refresh.StockChanged.Count > 0)
            {
                View.RenderLines();
            }

            if (refresh.NeedsReview)
            {
                View.ShowMessage(
                    ReviewMessage(refresh), refresh.Discontinued.Count > 0 || refresh.UnitChanged.Count > 0 ? Tone.Danger : Tone.Warning);
                return;
            }

            if (refresh.StockChanged.Count > 0)
            {
                stockNote = $"\nĐã cập nhật tồn kho mới nhất của {refresh.StockChanged.Count} sản phẩm (có bán hàng / nhập hàng trong lúc lập phiếu).";
            }
        }

        var below = Draft.BelowCostLines.Count();
        var message =
            $"Hoàn thành phiếu nhập từ {Supplier?.Name}?\n\n"
            + $"{Draft.Lines.Count} sản phẩm · tổng {Vnd.Format(Draft.Total)} · đã trả {Vnd.Format(Draft.PaidAmount)} · ghi nợ {Vnd.Format(Draft.DebtAmount)}.\n"
            + "Tồn kho và giá vốn sẽ được cập nhật; phiếu đã hoàn thành không sửa hay hủy được (chỉ trả hàng NCC)."
            + stockNote
            + (below > 0 ? $"\n\n⚠ {below} sản phẩm sẽ có giá bán ≤ giá vốn mới." : string.Empty);
        if (!View.Confirm(message, "Hoàn thành nhập kho", "Hoàn thành"))
        {
            return;
        }

        if ((Draft.IsDirty || Draft.Id is null) && !await SaveAsync(showMessage: false))
        {
            return;
        }

        if (!ViewAlive)
        {
            return;
        }

        SetBusy(true);
        Result<GoodsReceiptCompletion> result;
        try
        {
            var id = Draft.Id!.Value;
            result = await UseAsync<IGoodsReceiptService, Result<GoodsReceiptCompletion>>(s => s.CompleteAsync(id));
        }
        finally
        {
            SetBusy(false);
        }

        if (!ViewAlive)
        {
            return;
        }

        if (result.IsFailure)
        {
            if (!await ReportIfClosedElsewhereAsync(result.Error))
            {
                View.ShowMessage(result.Error.Message, Tone.Danger);
            }

            return;
        }

        Saved = true;
        View.ShowCompletion(result.Value, Supplier?.Name ?? string.Empty);
        View.CloseEditor();
    }

    /// <summary>Why F9 stopped to let the user look again (the preview already shows the new figures).</summary>
    public static string ReviewMessage(GoodsReceiptCatalogRefresh refresh)
    {
        ArgumentNullException.ThrowIfNull(refresh);
        if (refresh.Discontinued.Count > 0)
        {
            return $"{Names(refresh.Discontinued)} vừa ngừng kinh doanh – hãy bỏ dòng này rồi hoàn thành lại.";
        }

        if (refresh.UnitChanged.Count > 0)
        {
            return $"Quy cách đóng gói của {Names(refresh.UnitChanged)} vừa thay đổi – chọn dòng, bấm Đổi đơn vị (Ctrl+U) "
                + "và kiểm tra lại số lượng, giá nhập rồi hoàn thành lại.";
        }

        return $"Giá vốn / giá bán của {refresh.PriceChanged.Count} sản phẩm đã thay đổi từ khi mở phiếu ({Names(refresh.PriceChanged)}). "
            + "Cột giá vốn mới và lãi % đã được cập nhật – kiểm tra lại rồi nhấn Hoàn thành (F9).";
    }

    private static string Names(IReadOnlyList<GoodsReceiptDraftLine> lines) =>
        string.Join(", ", lines.Take(3).Select(l => l.ProductName)) + (lines.Count > 3 ? "…" : string.Empty);

    /// <summary>
    /// After a refused save or post: when the draft is no longer a draft (completed or cancelled on another
    /// machine, or deleted) tells the user, marks the list stale and closes the editor. False for any other error.
    /// </summary>
    private async Task<bool> ReportIfClosedElsewhereAsync(Error error)
    {
        if (Draft.Id is not { } id || (error.Code != "receipt.status" && error != PurchasingErrors.ReceiptNotFound))
        {
            return false;
        }

        var (current, offset) = await UseScopeAsync(async sp =>
            (await sp.GetRequiredService<IGoodsReceiptService>().GetAsync(id),
             (sp.GetService<SalesOptions>() ?? SalesOptions.Default).StoreUtcOffset));
        if (!ViewAlive)
        {
            return true;
        }

        string message;
        if (current.IsFailure)
        {
            message = $"Phiếu nhập {Draft.Code} không còn tồn tại (có thể đã bị xóa ở máy khác).";
        }
        else if (current.Value.Status == GoodsReceiptStatus.Draft)
        {
            return false;
        }
        else
        {
            message = current.Value.Status == GoodsReceiptStatus.Completed
                ? $"Phiếu nhập {Draft.Code} đã được hoàn thành nhập kho ở máy khác"
                  + (current.Value.CompletedAt is { } at ? $" lúc {at.ToOffset(offset):HH:mm dd/MM}" : string.Empty)
                  + ". Các thay đổi trên màn hình này không được lưu; nếu cần, hãy lập phiếu nhập bổ sung hoặc trả hàng NCC."
                : $"Phiếu nhập {Draft.Code} đã bị hủy ở máy khác"
                  + (current.Value.CancelReason is { Length: > 0 } reason ? $" (lý do: {reason})" : string.Empty)
                  + ". Các thay đổi trên màn hình này không được lưu.";
        }

        ClosedElsewhere = true;
        Saved = true;
        View.RenderTotals();
        View.ShowInfo(message, Title);
        View.CloseEditor();
        return true;
    }

    private void SetBusy(bool busy)
    {
        Busy = busy;
        if (ViewAlive)
        {
            View.SetBusy(busy);
        }
    }

    private void OnDraftChanged(object? sender, EventArgs e)
    {
        if (ViewAlive)
        {
            View.RenderTotals();
        }
    }
}
