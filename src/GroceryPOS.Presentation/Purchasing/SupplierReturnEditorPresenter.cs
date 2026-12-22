using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Inventory;
using GroceryPOS.Application.Partners;
using GroceryPOS.Application.Purchasing;
using GroceryPOS.Application.Sales;
using GroceryPOS.Domain.Sales;
using GroceryPOS.Presentation.Mvp;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Presentation.Purchasing;

/// <summary>What the line editor boxes hold (half-typed values already committed).</summary>
public sealed record SupplierReturnLineEdit(decimal Quantity, decimal UnitPrice);

/// <summary>A supplier in the editor's drop-down.</summary>
public sealed record SupplierReturnSupplierOption(int Id, string Display);

/// <summary>The Trả hàng nhà cung cấp editor as seen by its presenter.</summary>
public interface ISupplierReturnEditorView : IView
{
    /// <summary>The line selected in the grid.</summary>
    SupplierReturnSheetLine? SelectedLine { get; }

    /// <summary>Redraws the mode line, receipt number box, supplier box, scan buttons and receipt-only columns.</summary>
    void RenderHeader();

    /// <summary>Refills the grid (selecting <paramref name="select"/> or keeping the selection), the line editor and the totals.</summary>
    void RenderLines(SupplierReturnSheetLine? select = null);

    /// <summary>Redraws totals, settlement, status line and the Trả hàng button (the sheet changed).</summary>
    void RenderTotals();

    /// <summary>Commits the line editor boxes, clears their errors and returns what they hold.</summary>
    SupplierReturnLineEdit ReadLineInput();

    /// <summary>Marks the return price box with <paramref name="message"/> and focuses it.</summary>
    void ShowPriceError(string message);

    /// <summary>Marks the receipt number box (null clears it).</summary>
    void ShowReceiptError(string? message);

    /// <summary>The message line under the scan box.</summary>
    void ShowMessage(string message, Tone tone);

    /// <summary>Audible error for a failed scan.</summary>
    void Beep();

    /// <summary>Empties (optionally) and focuses the scan box.</summary>
    void FocusScan(bool clear);

    /// <summary>Focuses the quantity box of the selected line.</summary>
    void FocusLineEditor();

    /// <summary>Focuses the return price box of the selected line.</summary>
    void FocusPrice();

    void FocusGrid();

    /// <summary>The product search (F3); null when the user backed out.</summary>
    StockItem? PickProduct(IReadOnlyList<StockItem> choices, string search);

    /// <summary>Disables Trả hàng and shows the wait cursor while checking or posting.</summary>
    void SetBusy(bool busy);

    /// <summary>Closes the editor as posted.</summary>
    void CloseEditor();
}

/// <summary>
/// Trả hàng nhà cung cấp editor logic over <see cref="SupplierReturnSheet"/>: a return against a goods receipt (PN…)
/// or a free return to a supplier, scan (<c>6*mã</c>), F3 search, F7 everything on the receipt, the line editor,
/// settlement (offset the debt first or a typed refund), reason and note, F9 post. The editor can stay open while
/// the store keeps selling, so before the confirmation the receipt / products and the supplier's debt are re-read:
/// a pick that no longer fits is lowered and a changed settlement is shown for review instead of being posted on
/// old figures. The service double-checks the debt (<see cref="CreateSupplierReturnRequest.ExpectedSupplierDebt"/>).
/// </summary>
public sealed class SupplierReturnEditorPresenter : Presenter<ISupplierReturnEditorView>
{
    public const string Title = "Trả hàng nhà cung cấp";

    public const string NoSheetMessage = "Nhập số phiếu nhập hoặc chọn nhà cung cấp trước.";

    private IReadOnlyList<StockItem> _catalog = [];
    private IReadOnlyList<SupplierDto> _suppliers = [];
    private TimeSpan _storeOffset = SalesOptions.Default.StoreUtcOffset;

    public SupplierReturnEditorPresenter(IServiceScopeFactory scopeFactory)
        : base(scopeFactory)
    {
        using var scope = scopeFactory.CreateScope();
        _storeOffset = (scope.ServiceProvider.GetService<SalesOptions>() ?? SalesOptions.Default).StoreUtcOffset;
    }

    /// <summary>The return being prepared; null until a receipt is loaded or a supplier chosen.</summary>
    public SupplierReturnSheet? Sheet { get; private set; }

    public IReadOnlyList<SupplierDto> Suppliers => _suppliers;

    public IReadOnlyList<SupplierReturnSupplierOption> SupplierOptions =>
        _suppliers.Select(s => new SupplierReturnSupplierOption(s.Id, $"{s.Code} – {s.Name}")).ToList();

    public bool Busy { get; private set; }

    /// <summary>The posted return (set after a successful F9).</summary>
    public SupplierReturnReceipt? Posted { get; private set; }

    public SupplierReturnEditorPresenter For(IReadOnlyList<StockItem> catalog, IReadOnlyList<SupplierDto> suppliers)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(suppliers);
        _catalog = catalog;
        _suppliers = suppliers;
        UseSheet(null);
        Busy = false;
        Posted = null;
        return this;
    }

    // ---- Texts ------------------------------------------------------------------------------------------

    public string ModeInfo => Sheet switch
    {
        { Receipt: { } receipt } byReceipt =>
            $"Theo phiếu nhập {receipt.Code} ngày {receipt.ReceiptDate.ToOffset(_storeOffset):dd/MM/yyyy} · {receipt.SupplierName} · công nợ hiện tại {Vnd.Format(byReceipt.SupplierDebt)}",
        { } free => $"Trả không theo phiếu · {free.SupplierName} · công nợ hiện tại {Vnd.Format(free.SupplierDebt)}",
        _ => "Trả theo phiếu nhập (giá trả tối đa bằng giá nhập thực tế) hoặc chọn nhà cung cấp để trả không theo phiếu.",
    };

    /// <summary>"Trả hết theo phiếu (F7)" and the receipt columns (SL nhập, Đã trả) are shown.</summary>
    public bool IsAgainstReceipt => Sheet?.IsAgainstReceipt == true;

    /// <summary>Receipt columns are shown before anything is chosen too (the common case).</summary>
    public bool ShowReceiptColumns => Sheet?.IsAgainstReceipt != false;

    public bool CanScan => Sheet is not null;

    /// <summary>The supplier the drop-down shows (free return only).</summary>
    public int? SelectedSupplierId => Sheet is { IsAgainstReceipt: false } free ? free.SupplierId : null;

    public static string LineTitle(SupplierReturnSheetLine? line) =>
        line is null ? "Chọn một dòng để sửa" : $"{line.ProductCode} – {line.ProductName}";

    public static string LineInfo(SupplierReturnSheetLine? line)
    {
        if (line is null)
        {
            return string.Empty;
        }

        var max = line.IsPack
            ? $"Trả được tối đa {SupplierReturnSheet.FormatQty(line.MaxQuantity)} {line.PackName} ({SupplierReturnSheet.FormatQty(line.BaseMaxQuantity)} {line.BaseUnit})"
            : $"Trả được tối đa {SupplierReturnSheet.FormatQty(line.MaxQuantity)} {line.Unit}";
        var per = line.IsPack ? $" / {line.PackName}" : string.Empty;
        return $"{max} · tồn {SupplierReturnSheet.FormatQty(line.StockQuantity)} {line.BaseUnit}\n"
            + (line.MaxUnitPrice is { } cap ? $"Giá nhập thực tế {Vnd.Format(cap)}{per} (giá trả tối đa)\n" : string.Empty)
            + $"Giá vốn hiện tại {Vnd.Format(line.CostPrice)} / {line.BaseUnit}"
            + (line.Packs.Count > 0 ? $"\nTrả theo: {PackChoices(line)} (Ctrl+U để đổi)" : string.Empty);
    }

    /// <summary>"lon · lốc 6 · thùng 24" – the units a line can go back in.</summary>
    public static string PackChoices(SupplierReturnSheetLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return string.Join(" · ", new[] { line.BaseUnit }.Concat(line.Packs.Select(p => $"{p.Name} {p.Factor}")));
    }

    /// <summary>Title of the return price box: "Giá trả / thùng" for a pack.</summary>
    public static string PriceCaption(SupplierReturnSheetLine? line) =>
        line is { IsPack: true } ? $"Giá trả / {line.PackName}" : "Giá trả";

    /// <summary>Đổi đơn vị (Ctrl+U) is offered: the line has packs or is still in a pack.</summary>
    public static bool CanChangeUnit(SupplierReturnSheetLine? line) => line is { IsExhausted: false } && (line.Packs.Count > 0 || line.IsPack);

    /// <summary>The line editor boxes are enabled (something can still be returned from the line).</summary>
    public static bool CanEditLine(SupplierReturnSheetLine? line) => line is { IsExhausted: false };

    /// <summary>Colour of a grid cell (by bound property name); <see cref="Tone.Normal"/> keeps the default.</summary>
    public static Tone CellTone(SupplierReturnSheetLine line, string property)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (line.IsExhausted)
        {
            return Tone.Muted;
        }

        return property switch
        {
            nameof(SupplierReturnSheetLine.Quantity) or nameof(SupplierReturnSheetLine.Amount) when line.IsSelected => Tone.Info,
            nameof(SupplierReturnSheetLine.UnitPrice) when line.IsSelected && line.UnitPrice < line.CostPrice => Tone.Warning,
            nameof(SupplierReturnSheetLine.LimitText) => line.IsUnitStale ? Tone.Danger : Tone.Warning,
            nameof(SupplierReturnSheetLine.UnitDisplay) when line.IsUnitStale => Tone.Danger,
            nameof(SupplierReturnSheetLine.UnitDisplay) when line.IsPack => Tone.Info,
            _ => Tone.Normal,
        };
    }

    /// <summary>Quantity and Amount of a picked line are drawn bold.</summary>
    public static bool IsCellBold(SupplierReturnSheetLine line, string property) =>
        line is { IsExhausted: false, IsSelected: true }
        && property is nameof(SupplierReturnSheetLine.Quantity) or nameof(SupplierReturnSheetLine.Amount);

    /// <summary>"3 SP · SL 12 · giá trị hàng trả … · lỗ … so với giá vốn" (amber on a loss).</summary>
    public (string Text, Tone Tone) TotalsLine
    {
        get
        {
            if (Sheet is not { } sheet)
            {
                return (string.Empty, Tone.Normal);
            }

            var diff = sheet.CostDifference;
            var text = $"{sheet.SelectedLineCount} SP · SL {SupplierReturnSheet.FormatQty(sheet.TotalQuantity)} · giá trị hàng trả {Vnd.Format(sheet.Total)}"
                + (sheet.SelectedLineCount > 0 && diff != 0
                    ? $" · {(diff < 0 ? "lỗ" : "lãi")} {Vnd.Format(Math.Abs(diff))} so với giá vốn"
                    : string.Empty);
            return (text, diff < 0 ? Tone.Warning : Tone.Normal);
        }
    }

    /// <summary>"Cấn trừ nợ … · nợ còn …" (red when the store would end up owed money).</summary>
    public (string Text, Tone Tone) DebtLine => Sheet is not { } sheet
        ? (string.Empty, Tone.Muted)
        : ($"Cấn trừ nợ {Vnd.Format(sheet.DebtOffset)} · nợ còn {Vnd.Format(sheet.DebtAfter)}", sheet.DebtAfter < 0 ? Tone.Danger : Tone.Muted);

    /// <summary>The line above the buttons: what blocks posting, or the summary in green.</summary>
    public (string Text, Tone Tone) Status
    {
        get
        {
            if (Sheet is not { } sheet)
            {
                return ("Chưa chọn phiếu nhập hoặc nhà cung cấp.", Tone.Muted);
            }

            if (sheet.Blocker is { } blocker)
            {
                return (blocker, sheet.SelectedLineCount == 0 || sheet.Reason is null ? Tone.Muted : Tone.Danger);
            }

            return (sheet.Summary + ".", Tone.Success);
        }
    }

    /// <summary>The Trả hàng (F9) button is enabled.</summary>
    public bool CanSubmit => !Busy && Sheet is { CanSubmit: true };

    /// <summary>The refund method radios are enabled (the supplier pays something back).</summary>
    public bool CanChooseRefundMethod => Sheet is { RefundAmount: > 0 };

    /// <summary>Closing the editor should ask before dropping the picked lines.</summary>
    public bool ShouldConfirmClose => !Busy && Posted is null && Sheet is { SelectedLineCount: > 0 };

    // ---- Mode -------------------------------------------------------------------------------------------

    /// <summary>Opens the editor on a receipt number or a supplier (from Công nợ NCC), or empty.</summary>
    public async Task StartAsync(string? receiptCode = null, int? supplierId = null)
    {
        View.RenderHeader();
        View.RenderLines();
        if (!string.IsNullOrWhiteSpace(receiptCode))
        {
            await LoadReceiptAsync(receiptCode);
        }
        else if (supplierId is { } id && _suppliers.Any(s => s.Id == id))
        {
            await StartFreeReturnAsync(id);
        }
    }

    /// <summary>Số phiếu nhập + Enter: the receipt with what can still be returned per line.</summary>
    public async Task LoadReceiptAsync(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || Busy || !ConfirmDiscard())
        {
            return;
        }

        SetBusy(true);
        Result<ReturnableReceiptDto> result;
        try
        {
            result = await UseAsync<ISupplierReturnService, Result<ReturnableReceiptDto>>(s => s.GetReturnableAsync(code));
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
            View.Beep();
            View.ShowReceiptError(result.Error.Message);
            return;
        }

        View.ShowReceiptError(null);
        UseSheet(SupplierReturnSheet.FromReceipt(result.Value, _catalog));
        View.ShowMessage(
            result.Value.CanReturn
                ? "Chọn số lượng trả: quét mã (mã thùng = trả cả thùng), Space = trả hết dòng, F7 = trả hết theo phiếu, Ctrl+U = đổi đơn vị. Giá trả mặc định là giá nhập thực tế của phiếu."
                : "Phiếu nhập này không còn hàng nào có thể trả.",
            result.Value.CanReturn ? Tone.Muted : Tone.Danger);
        View.FocusGrid();
    }

    /// <summary>
    /// A supplier chosen in the drop-down: a free return. The supplier is re-read so the settlement starts from
    /// today's debt, not the one in the list loaded when the editor opened.
    /// </summary>
    public async Task StartFreeReturnAsync(int supplierId)
    {
        if (Sheet is { IsAgainstReceipt: false } current && current.SupplierId == supplierId)
        {
            return;
        }

        if (Busy || !ConfirmDiscard() || _suppliers.FirstOrDefault(s => s.Id == supplierId) is not { } listed)
        {
            View.RenderHeader();
            return;
        }

        SetBusy(true);
        Result<SupplierDto> fresh;
        try
        {
            fresh = await UseAsync<ISupplierService, Result<SupplierDto>>(s => s.GetAsync(supplierId));
        }
        finally
        {
            SetBusy(false);
        }

        if (!ViewAlive)
        {
            return;
        }

        if (fresh.IsFailure)
        {
            View.ShowMessage(fresh.Error.Message, Tone.Danger);
            View.RenderHeader();
            return;
        }

        var supplier = fresh.Value;
        _suppliers = _suppliers.Select(s => s.Id == supplier.Id ? supplier : s).ToList();
        View.ShowReceiptError(null);
        UseSheet(SupplierReturnSheet.ForSupplier(supplier.Id, supplier.Name, supplier.DebtBalance, _catalog));
        View.ShowMessage(
            "Trả không theo phiếu nhập: quét mã sản phẩm cần trả (mã thùng = trả cả thùng, Ctrl+U = đổi đơn vị). Giá trả mặc định là giá vốn hiện tại."
            + (supplier.DebtBalance != listed.DebtBalance ? $" Công nợ đã cập nhật: {Vnd.Format(supplier.DebtBalance)}." : string.Empty),
            Tone.Muted);
        View.FocusScan(clear: true);
    }

    // ---- Lines ------------------------------------------------------------------------------------------

    /// <summary>Scan box Enter: adds the product or one more of it; an unknown code beeps and stays reported.</summary>
    public void Scan(string? text)
    {
        if (Sheet is not { } sheet)
        {
            View.ShowMessage(NoSheetMessage, Tone.Danger);
            return;
        }

        var result = sheet.Scan(text);
        if (result.Outcome != SupplierReturnScanOutcome.Empty)
        {
            if (!result.IsSuccess)
            {
                View.Beep();
            }

            View.ShowMessage(result.Message, result.IsSuccess ? Tone.Muted : Tone.Danger);
            View.RenderLines(result.Line);
        }

        View.FocusScan(clear: true);
    }

    /// <summary>
    /// Tìm SP (F3): against a receipt only its products, otherwise products in stock; adds one and goes to its quantity.
    /// </summary>
    public void PickProduct(string? search)
    {
        if (Sheet is not { } sheet)
        {
            View.ShowMessage(NoSheetMessage, Tone.Danger);
            return;
        }

        var choices = sheet.IsAgainstReceipt
            ? sheet.Catalog.Where(p => sheet.Find(p.ProductId) is not null).ToList()
            : sheet.Catalog.Where(p => p.StockQuantity > 0).ToList();
        if (View.PickProduct(choices, search ?? string.Empty) is not { } product)
        {
            return;
        }

        var result = sheet.Add(product.ProductId);
        View.ShowMessage(result.Message, result.IsSuccess ? Tone.Muted : Tone.Danger);
        View.FocusScan(clear: true);
        View.RenderLines(result.Line);
        View.FocusLineEditor();
    }

    /// <summary>Trả hết theo phiếu (F7).</summary>
    public void ReturnAll()
    {
        if (Sheet is not { Receipt: { } receipt } sheet)
        {
            return;
        }

        sheet.ReturnAll();
        View.ShowMessage($"Đã chọn trả toàn bộ hàng còn trả được của phiếu {receipt.Code}.", Tone.Muted);
        View.RenderLines();
    }

    /// <summary>Space on a row: everything returnable of the line, or nothing when fully picked.</summary>
    public void ToggleSelected()
    {
        if (Sheet is { } sheet && View.SelectedLine is { } line)
        {
            sheet.ToggleLine(line.ProductId);
            View.RenderLines(line);
        }
    }

    /// <summary>
    /// Đổi đơn vị (Ctrl+U): the selected line goes back by the next unit (lon → lốc → thùng → lon); the goods picked
    /// stay the same where whole packs allow, and the message says what the line now holds.
    /// </summary>
    public void ChangeUnitSelected()
    {
        if (Sheet is not { } sheet || View.SelectedLine is not { } line)
        {
            View.ShowMessage(Sheet is null ? NoSheetMessage : "Chọn một dòng để đổi đơn vị.", Tone.Danger);
            return;
        }

        var before = line.BaseQuantity;
        var result = sheet.NextUnit(line.ProductId);
        if (result.IsFailure)
        {
            View.Beep();
            View.ShowMessage(result.Error.Message, Tone.Danger);
            return;
        }

        var changed = result.Value;
        var text = $"{changed.ProductName}: trả theo {changed.UnitDisplay}"
            + (changed.IsSelected ? $" – {changed.QuantityText} × {Vnd.Format(changed.UnitPrice)}" : string.Empty)
            + (changed.BaseQuantity < before
                ? $". Chỉ trả nguyên {changed.PackName}: {SupplierReturnSheet.FormatQty(before - changed.BaseQuantity)} {changed.BaseUnit} lẻ không còn trong phiếu"
                : string.Empty)
            + ".";
        View.ShowMessage(text, changed.BaseQuantity < before ? Tone.Warning : Tone.Muted);
        View.RenderLines(changed);
        View.FocusLineEditor();
    }

    /// <summary>+ / − on a row.</summary>
    public void StepSelected(int delta)
    {
        if (Sheet is { } sheet && View.SelectedLine is { } line)
        {
            sheet.Step(line.ProductId, delta);
            View.RenderLines(line);
        }
    }

    /// <summary>
    /// Ghi dòng (Enter): a rejected price is shown on its box and nothing changes; a quantity above what can be
    /// returned is capped and said so. Quantity Enter moves to the price, price Enter back to the scan box.
    /// </summary>
    public bool ApplyLine(bool nextToPrice)
    {
        if (Sheet is not { } sheet || View.SelectedLine is not { } line)
        {
            return false;
        }

        var input = View.ReadLineInput();
        var price = sheet.SetUnitPrice(line.ProductId, input.UnitPrice);
        if (price.IsFailure)
        {
            View.ShowPriceError(price.Error.Message);
            return false;
        }

        sheet.SetQuantity(line.ProductId, input.Quantity);
        if (line.Quantity < input.Quantity)
        {
            View.ShowMessage(
                $"\"{line.ProductName}\" chỉ có thể trả tối đa {SupplierReturnSheet.FormatQty(line.MaxQuantity)} {line.Unit}.", Tone.Danger);
        }

        View.RenderLines(line);
        if (nextToPrice)
        {
            View.FocusPrice();
        }
        else
        {
            View.FocusScan(clear: false);
        }

        return true;
    }

    /// <summary>Bỏ dòng (Del): a free-return line goes away, a receipt line goes back to 0.</summary>
    public void RemoveSelected()
    {
        if (Sheet is { } sheet && View.SelectedLine is { } line && sheet.Remove(line.ProductId))
        {
            View.ShowMessage(sheet.IsAgainstReceipt ? $"Không trả {line.ProductName}." : $"Đã bỏ {line.ProductName} khỏi phiếu.", Tone.Muted);
            View.RenderLines();
        }
    }

    // ---- Settlement, reason ----------------------------------------------------------------------------

    public void SetAutoSettle(bool auto) => Sheet?.SetAutoSettle(auto);

    public void SetRefundAmount(decimal amount) => Sheet?.SetRefundAmount(amount);

    public void SetRefundByCash(bool cash) => Sheet?.SetRefundMethod(cash ? PaymentMethod.Cash : PaymentMethod.BankTransfer);

    public void SetReason(string? reason) => Sheet?.SetReason(reason);

    public void SetNote(string? note) => Sheet?.SetNote(note);

    // ---- Submit -----------------------------------------------------------------------------------------

    /// <summary>
    /// Trả hàng (F9): re-reads the receipt / products and the supplier's debt, stops for review when what would be
    /// posted changed, asks for confirmation, posts and closes with the summary.
    /// </summary>
    public async Task SubmitAsync()
    {
        if (Busy || Sheet is not { } sheet)
        {
            return;
        }

        if (sheet.Blocker is { } blocker)
        {
            View.ShowMessage(blocker, Tone.Danger);
            return;
        }

        var check = await RefreshAsync(sheet);
        if (!ViewAlive || check.Stop)
        {
            return;
        }

        var request = sheet.BuildRequest();
        if (request.IsFailure)
        {
            View.ShowMessage(request.Error.Message, Tone.Danger);
            return;
        }

        var confirm = $"{sheet.Summary}?\n\nHàng sẽ được xuất khỏi kho ngay và phiếu trả hàng không sửa được sau khi lưu.{check.Note}";
        if (!View.Confirm(confirm, Title, "Trả hàng"))
        {
            return;
        }

        SetBusy(true);
        Result<SupplierReturnReceipt> result;
        try
        {
            result = await UseAsync<ISupplierReturnService, Result<SupplierReturnReceipt>>(s => s.CreateAsync(request.Value));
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
            // Something changed in the last second (debt, stock, an earlier return): show the current figures.
            var after = await RefreshAsync(sheet);
            if (ViewAlive && !after.Stop)
            {
                View.ShowMessage(result.Error.Message, Tone.Danger);
            }

            return;
        }

        Posted = result.Value;
        View.ShowInfo(PostedMessage(result.Value), Title);
        View.CloseEditor();
    }

    /// <summary>The summary shown after posting.</summary>
    public static string PostedMessage(SupplierReturnReceipt posted)
    {
        ArgumentNullException.ThrowIfNull(posted);
        var ret = posted.Return;
        return $"Đã lập phiếu trả hàng {ret.Code}.\n\n"
            + $"Giá trị hàng trả: {Vnd.Format(ret.Total)}\n"
            + (ret.RefundAmount > 0 ? $"NCC hoàn lại: {Vnd.Format(ret.RefundAmount)} ({ret.RefundMethodName})\n" : string.Empty)
            + (ret.DebtOffset > 0 ? $"Cấn trừ công nợ: {Vnd.Format(ret.DebtOffset)}\n" : string.Empty)
            + $"Công nợ còn lại với {ret.SupplierName}: {Vnd.Format(posted.SupplierDebtBalance)}";
    }

    /// <summary>Why F9 stopped to let the user look again (the grid and totals already show the new figures).</summary>
    public static string ReviewMessage(SupplierReturnRefresh refresh)
    {
        ArgumentNullException.ThrowIfNull(refresh);
        var parts = new List<string>();
        if (refresh.Lowered.Count > 0)
        {
            parts.Add($"Đã giảm số lượng trả ở {refresh.Lowered.Count} dòng vì tồn kho / số còn trả được đã thay đổi ({Names(refresh.Lowered)})");
        }

        if (refresh.DebtChanged)
        {
            parts.Add($"Công nợ nhà cung cấp đã thay đổi từ {Vnd.Format(refresh.DebtBefore)} thành {Vnd.Format(refresh.DebtAfter)}");
        }
        else if (refresh.SettlementChanged)
        {
            parts.Add("Giá vốn của sản phẩm đã thay đổi nên giá trị hàng trả được tính lại");
        }

        return string.Join(". ", parts) + ". Kiểm tra lại rồi nhấn Trả hàng (F9).";
    }

    private static string Names(IReadOnlyList<SupplierReturnSheetLine> lines) =>
        string.Join(", ", lines.Take(3).Select(l => l.ProductName)) + (lines.Count > 3 ? "…" : string.Empty);

    /// <summary>
    /// Re-reads the receipt (or the supplier) and the products and applies them to the sheet. Stop = the user must
    /// look again (or the receipt can no longer be read); Note = what changed without needing a review.
    /// </summary>
    private async Task<(bool Stop, string Note)> RefreshAsync(SupplierReturnSheet sheet)
    {
        SetBusy(true);
        (Result<IReadOnlyList<StockItem>> Stock, Result<ReturnableReceiptDto>? Receipt, Result<SupplierDto>? Supplier) loaded;
        try
        {
            loaded = await UseScopeAsync(async sp =>
            {
                var stock = await sp.GetRequiredService<IInventoryService>().GetStockListAsync();
                return sheet.Receipt is { } receipt
                    ? (stock, await sp.GetRequiredService<ISupplierReturnService>().GetReturnableAsync(receipt.Code), (Result<SupplierDto>?)null)
                    : (stock, (Result<ReturnableReceiptDto>?)null, await sp.GetRequiredService<ISupplierService>().GetAsync(sheet.SupplierId));
            });
        }
        finally
        {
            SetBusy(false);
        }

        if (!ViewAlive || !ReferenceEquals(sheet, Sheet))
        {
            return (true, string.Empty);
        }

        if (loaded.Receipt is { IsFailure: true } failed)
        {
            View.ShowMessage(failed.Error.Message, Tone.Danger);
            return (true, string.Empty);
        }

        if (loaded.Stock.IsFailure || loaded.Supplier is { IsFailure: true })
        {
            // Not re-read: the service still checks stock, earlier returns and the debt on posting.
            return (false, string.Empty);
        }

        var refresh = loaded.Receipt is { } receiptResult
            ? sheet.Refresh(receiptResult.Value, loaded.Stock.Value)
            : sheet.Refresh(loaded.Supplier!.Value.DebtBalance, loaded.Stock.Value);
        _catalog = loaded.Stock.Value;
        if (refresh.NeedsReview || refresh.Updated.Count > 0 || refresh.DebtChanged)
        {
            View.RenderHeader();
            View.RenderLines();
        }

        if (refresh.NeedsReview)
        {
            View.ShowMessage(ReviewMessage(refresh), refresh.Lowered.Count > 0 ? Tone.Danger : Tone.Warning);
            return (true, string.Empty);
        }

        var note = string.Empty;
        if (refresh.DebtChanged)
        {
            note += $"\nCông nợ hiện tại đã cập nhật: {Vnd.Format(refresh.DebtAfter)} (trước đó {Vnd.Format(refresh.DebtBefore)}).";
        }

        if (refresh.Updated.Count > 0)
        {
            note += $"\nĐã cập nhật tồn kho / giá vốn mới nhất của {refresh.Updated.Count} sản phẩm.";
        }

        return (false, note);
    }

    private bool ConfirmDiscard() =>
        Sheet is not { SelectedLineCount: > 0 }
        || View.Confirm("Bỏ các sản phẩm đã chọn trên phiếu hiện tại?", Title, "Bỏ chọn", danger: true);

    /// <summary>Switches to <paramref name="sheet"/>, carrying over the reason, note and refund method.</summary>
    private void UseSheet(SupplierReturnSheet? sheet)
    {
        var previous = Sheet;
        if (previous is not null)
        {
            previous.Changed -= OnSheetChanged;
        }

        Sheet = sheet;
        if (sheet is not null)
        {
            if (previous is not null)
            {
                sheet.SetReason(previous.Reason);
                sheet.SetNote(previous.Note);
                sheet.SetRefundMethod(previous.RefundMethod);
            }

            sheet.Changed += OnSheetChanged;
        }

        if (ViewAlive)
        {
            View.RenderHeader();
            View.RenderLines();
        }
    }

    private void SetBusy(bool busy)
    {
        Busy = busy;
        if (ViewAlive)
        {
            View.SetBusy(busy);
        }
    }

    private void OnSheetChanged(object? sender, EventArgs e)
    {
        if (ViewAlive)
        {
            View.RenderTotals();
        }
    }
}
