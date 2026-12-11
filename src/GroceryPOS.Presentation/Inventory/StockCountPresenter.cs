using System.Globalization;
using System.Text;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Inventory;
using GroceryPOS.Presentation.Mvp;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Presentation.Inventory;

/// <summary>The Kiểm kê kho window as seen by its presenter.</summary>
public interface IStockCountView : IView
{
    /// <summary>Redraws KPI cards, filter, status line, grid rows, the selected line editor and the buttons.</summary>
    void Render();

    /// <summary>Commits a half-typed counted quantity and returns it (null = box empty).</summary>
    decimal? CommitCounted();

    /// <summary>Shows a message under "Số lượng thực tế" (null clears it).</summary>
    void ShowCountedError(string? message);

    void FocusCounted();

    void FocusScan();

    /// <summary>Audible "not found" for a scanner user who is not looking at the screen.</summary>
    void Beep();

    /// <summary>Puts <paramref name="text"/> on the clipboard; false (after telling the user) when it is unavailable.</summary>
    bool CopyToClipboard(string text);
}

/// <summary>Which lines the Kiểm kê grid shows.</summary>
public enum StockCountFilter
{
    All,
    Uncounted,
    Mismatch,
    Matched,
}

/// <summary>A KPI card of the Kiểm kê window: value, note under it and accent.</summary>
public sealed record StockCountStat(string Value, string Note, Tone Tone);

/// <summary>A category in the "Thêm cả nhóm" list with its number of products in business.</summary>
public sealed record StockCountCategoryOption(int Id, string Name);

/// <summary>
/// Kiểm kê kho logic over <see cref="StockCountSheet"/>: scanning (each scan +1, <c>12*mã</c> +12), adding a category or
/// every product, typing counts line by line (Enter walks to the next uncounted product), a filter on
/// Tất cả / Chưa đếm / Lệch / Khớp, KPI cards, the status line, copying the variance list, and completing the count –
/// book quantities are re-read first, so a sale or receipt made while counting is named before the stock is overwritten.
/// </summary>
public sealed class StockCountPresenter : Presenter<IStockCountView>
{
    public const string Title = "Kiểm kê kho";

    public const string OpeningHint = "Tồn sổ sách lấy tại thời điểm mở phiếu. Sản phẩm chưa đếm sẽ giữ nguyên tồn.";

    private StockCountSheet? _sheet;
    private (string Text, Tone Tone)? _message;
    private bool _busy;

    public StockCountPresenter(IServiceScopeFactory scopeFactory)
        : base(scopeFactory)
    {
    }

    public StockCountSheet Sheet => _sheet ?? throw new InvalidOperationException("Call For(catalog) before using the presenter.");

    public StockCountFilter Filter { get; private set; } = StockCountFilter.All;

    public StockCountSheetLine? Selected { get; private set; }

    /// <summary>The saved count, once <see cref="CompleteAsync"/> succeeded.</summary>
    public StockCountResult? Saved { get; private set; }

    public bool IsBusy => _busy;

    /// <summary>Bumped whenever the lines, a count or the filter change; the view rebinds its grid only then.</summary>
    public int Revision { get; private set; }

    public IReadOnlyList<StockCountCategoryOption> Categories { get; private set; } = [];

    /// <summary>Captions of the filter segments with their line counts: "Tất cả (12)", "Chưa đếm (5)"…</summary>
    public IReadOnlyList<string> FilterNames =>
    [
        $"Tất cả ({Sheet.Lines.Count:#,0})",
        $"Chưa đếm ({Sheet.UncountedCount:#,0})",
        $"Lệch ({Sheet.MismatchCount:#,0})",
        $"Khớp ({Sheet.CountedCount - Sheet.MismatchCount:#,0})",
    ];

    /// <summary>Lines the grid shows under <see cref="Filter"/>, in sheet order.</summary>
    public IReadOnlyList<StockCountSheetLine> VisibleLines => Sheet.Lines.Where(Matches).ToList();

    public string EmptyText => Sheet.Lines.Count == 0
        ? "Quét mã hoặc thêm sản phẩm để bắt đầu kiểm kê."
        : Filter switch
        {
            StockCountFilter.Uncounted => "Đã đếm hết các sản phẩm trong phiếu.",
            StockCountFilter.Mismatch => "Chưa có sản phẩm nào lệch sổ sách.",
            StockCountFilter.Matched => "Chưa có sản phẩm nào khớp sổ sách.",
            _ => "Không có sản phẩm nào.",
        };

    /// <summary>Đã đếm: "7 / 12", "58 % · còn 5 SP chưa đếm".</summary>
    public StockCountStat Progress
    {
        get
        {
            var sheet = Sheet;
            if (sheet.Lines.Count == 0)
            {
                return new StockCountStat("0", "Chưa có sản phẩm trong phiếu", Tone.Muted);
            }

            var percent = Math.Round(100m * sheet.CountedCount / sheet.Lines.Count, 0, MidpointRounding.AwayFromZero);
            var note = sheet.UncountedCount == 0 ? "100 % · đã đếm hết" : $"{percent:0} % · còn {sheet.UncountedCount:#,0} SP chưa đếm";
            return new StockCountStat($"{sheet.CountedCount:#,0} / {sheet.Lines.Count:#,0}", note, sheet.UncountedCount == 0 ? Tone.Success : Tone.Info);
        }
    }

    public StockCountStat Shortage
    {
        get
        {
            var count = Sheet.Lines.Count(l => l.Variance < 0);
            return new StockCountStat(
                Signed(Sheet.ShortageValue),
                count == 0 ? "Không có SP thiếu" : $"{count:#,0} SP thiếu · theo giá vốn",
                count == 0 ? Tone.Muted : Tone.Danger);
        }
    }

    public StockCountStat Surplus
    {
        get
        {
            var count = Sheet.Lines.Count(l => l.Variance > 0);
            return new StockCountStat(
                Signed(Sheet.SurplusValue),
                count == 0 ? "Không có SP thừa" : $"{count:#,0} SP thừa · theo giá vốn",
                count == 0 ? Tone.Muted : Tone.Warning);
        }
    }

    public StockCountStat Net
    {
        get
        {
            var net = Sheet.NetVarianceValue;
            var matched = Sheet.CountedCount - Sheet.MismatchCount;
            var note = Sheet.CountedCount == 0 ? "Chưa đếm sản phẩm nào" : $"khớp {matched:#,0} / {Sheet.CountedCount:#,0} SP đã đếm";
            return new StockCountStat(Signed(net), note, Sheet.CountedCount == 0 ? Tone.Muted : net < 0 ? Tone.Danger : net > 0 ? Tone.Warning : Tone.Success);
        }
    }

    /// <summary>The status line: the last scan / action message, else the blocker, the warning or "ready".</summary>
    public (string Text, Tone Tone) Status
    {
        get
        {
            if (_message is { } message)
            {
                return message;
            }

            if (Sheet.Blocker is { } blocker)
            {
                return (Sheet.Lines.Count == 0 ? $"{blocker} {OpeningHint}" : blocker, Tone.Muted);
            }

            return Sheet.Warning is { } warning ? (warning, Tone.Warning) : ("Sẵn sàng hoàn tất kiểm kê (F9).", Tone.Success);
        }
    }

    public bool CanComplete => !_busy && Sheet.CanComplete;

    public bool CanEditSelected => !_busy && Selected is not null;

    public bool CanMatchRest => !_busy && Sheet.UncountedCount > 0;

    public bool CanDropRest => !_busy && Sheet.UncountedCount > 0;

    public bool CanCopy => Sheet.MismatchCount > 0;

    public string SelectedHeading => Selected is { } line ? $"{line.ProductCode} – {line.ProductName}" : "Chọn một dòng để nhập số lượng";

    public string SelectedDetail => Selected is { } line
        ? $"Tồn sổ sách: {Qty(line.Recorded)} {line.Unit} · giá vốn {Vnd.Format(line.UnitCost)}\nNhóm: {line.CategoryName}"
        : "Quét mã vạch ở ô trên, hoặc chọn dòng trong bảng rồi gõ số đếm được.";

    public string CountedCaption => Selected is { } line ? $"Số lượng thực tế ({line.Unit})" : "Số lượng thực tế";

    /// <summary>What the selected line's count means: "Thiếu 2 lon (−16.000 ₫)", "Khớp sổ sách", "Chưa đếm".</summary>
    public (string Text, Tone Tone) SelectedPreview
    {
        get
        {
            if (Selected is not { } line)
            {
                return (string.Empty, Tone.Muted);
            }

            return line.Variance switch
            {
                null => ("Chưa đếm – Enter để ghi và sang sản phẩm kế tiếp chưa đếm.", Tone.Muted),
                < 0 and var v => ($"Thiếu {Qty(-v)} {line.Unit} ({Signed(line.VarianceValue)})", Tone.Danger),
                > 0 and var v => ($"Thừa {Qty(v)} {line.Unit} ({Signed(line.VarianceValue)})", Tone.Warning),
                _ => ("Khớp sổ sách", Tone.Success),
            };
        }
    }

    /// <summary>Starts a new sheet over <paramref name="catalog"/>; call before the view is built.</summary>
    public StockCountPresenter For(IReadOnlyList<StockItem> catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _sheet = new StockCountSheet(catalog);
        _sheet.Changed += (_, _) => Revision++;
        Revision++;
        var collator = StringComparer.Create(Vnd.Culture, ignoreCase: true);
        Categories = catalog
            .Where(p => p.IsActive)
            .GroupBy(p => (p.CategoryId, p.CategoryName))
            .Select(g => new StockCountCategoryOption(g.Key.CategoryId, $"{g.Key.CategoryName} ({g.Count():#,0})"))
            .OrderBy(c => c.Name, collator)
            .ToList();
        Filter = StockCountFilter.All;
        Selected = null;
        Saved = null;
        _message = null;
        return this;
    }

    /// <summary>Scanner / typed code: counts the product (+1 or the <c>n*</c> prefix) and selects its line.</summary>
    public void Scan(string? input)
    {
        var result = Sheet.Scan(input);
        switch (result.Outcome)
        {
            case StockCountScanOutcome.Empty:
                return;
            case StockCountScanOutcome.NotFound:
                View.Beep();
                _message = (result.Message, Tone.Danger);
                break;
            default:
                _message = (result.Message, Tone.Success);
                ShowLine(result.Line!);
                break;
        }

        Render();
        View.FocusScan();
    }

    public void AddCategory(int? categoryId)
    {
        if (categoryId is not { } id)
        {
            return;
        }

        var added = Sheet.AddCategory(id);
        var name = Categories.FirstOrDefault(c => c.Id == id)?.Name ?? "nhóm";
        _message = added > 0
            ? ($"Đã thêm {added:#,0} sản phẩm của {name}.", Tone.Normal)
            : ($"Các sản phẩm của {name} đã có trong phiếu.", Tone.Muted);
        AfterAdd();
    }

    public void AddAll()
    {
        var added = Sheet.AddAllActive();
        _message = added > 0
            ? ($"Đã thêm {added:#,0} sản phẩm đang kinh doanh.", Tone.Normal)
            : ("Tất cả sản phẩm đang kinh doanh đã có trong phiếu.", Tone.Muted);
        AfterAdd();
    }

    /// <summary>The grid's current row changed (null when nothing is selected).</summary>
    public void Select(StockCountSheetLine? line)
    {
        if (line == Selected)
        {
            return;
        }

        Selected = line is not null && Sheet.Lines.Contains(line) ? line : null;
        View.ShowCountedError(null);
        Render();
    }

    public void SetFilter(StockCountFilter filter)
    {
        if (filter == Filter)
        {
            return;
        }

        Filter = filter;
        Revision++;
        KeepSelectionVisible();
        Render();
    }

    /// <summary>
    /// Writes the typed count on the selected line ("Ghi số lượng", or Enter with <paramref name="moveNext"/>, which then
    /// selects the next uncounted product and focuses its box).
    /// </summary>
    public void ApplyCounted(bool moveNext)
    {
        if (Selected is not { } line || _busy)
        {
            return;
        }

        var typed = View.CommitCounted();
        var result = Sheet.SetCounted(line.ProductId, typed);
        if (result.IsFailure)
        {
            View.ShowCountedError(result.Error.Message);
            View.FocusCounted();
            return;
        }

        View.ShowCountedError(null);
        _message = null;
        if (!moveNext)
        {
            KeepSelectionVisible();
            Render();
            return;
        }

        if (Sheet.NextUncounted(line) is { } next)
        {
            if (!Matches(next))
            {
                Filter = StockCountFilter.Uncounted;
                Revision++;
            }

            Selected = next;
            Render();
            View.FocusCounted();
        }
        else
        {
            _message = ("Đã đếm hết các sản phẩm trong phiếu. Kiểm tra các dòng lệch rồi nhấn F9 để hoàn tất.", Tone.Success);
            KeepSelectionVisible();
            Render();
            View.FocusScan();
        }
    }

    /// <summary>"Xóa số đếm": the selected product goes back to not counted.</summary>
    public void ClearSelected()
    {
        if (Selected is { } line && !_busy)
        {
            Sheet.SetCounted(line.ProductId, null);
            _message = ($"{line.ProductName}: đã xóa số đếm.", Tone.Muted);
            KeepSelectionVisible();
            Render();
        }
    }

    /// <summary>"Bỏ dòng này": takes the selected product off the sheet and selects the line that took its place.</summary>
    public void RemoveSelected()
    {
        if (Selected is not { } line || _busy)
        {
            return;
        }

        var visible = VisibleLines.ToList();
        var index = visible.IndexOf(line);
        Sheet.Remove(line.ProductId);
        visible.Remove(line);
        Selected = visible.Count == 0 ? null : visible[Math.Clamp(index, 0, visible.Count - 1)];
        _message = ($"Đã bỏ {line.ProductCode} – {line.ProductName} khỏi phiếu.", Tone.Muted);
        Render();
    }

    /// <summary>"SP chưa đếm = sổ sách" (asks first: it states that every uncounted product is on the shelf as booked).</summary>
    public void MatchRest()
    {
        var uncounted = Sheet.UncountedCount;
        if (uncounted == 0 || _busy
            || !View.Confirm(
                $"Ghi nhận {uncounted:#,0} sản phẩm chưa đếm có số thực tế bằng tồn sổ sách?\n\nChỉ dùng khi đã kiểm tra các sản phẩm này trên kệ.",
                Title,
                "Ghi bằng sổ sách"))
        {
            return;
        }

        Sheet.MarkUncountedAsRecorded();
        _message = ($"Đã ghi {uncounted:#,0} sản phẩm khớp sổ sách.", Tone.Normal);
        KeepSelectionVisible();
        Render();
    }

    /// <summary>"Bỏ các SP chưa đếm": keeps only what was counted (their stock is untouched either way).</summary>
    public void DropRest()
    {
        if (_busy || Sheet.UncountedCount == 0)
        {
            return;
        }

        var removed = Sheet.RemoveUncounted();
        _message = ($"Đã bỏ {removed:#,0} sản phẩm chưa đếm khỏi phiếu.", Tone.Muted);
        KeepSelectionVisible();
        Render();
    }

    public void SetNote(string? note) => Sheet.SetNote(note);

    /// <summary>Puts the variance list on the clipboard (to send to the owner or check against the shelf again).</summary>
    public void CopyMismatches()
    {
        if (!CanCopy)
        {
            return;
        }

        if (View.CopyToClipboard(MismatchText()))
        {
            View.ToastSuccess($"Đã sao chép {Sheet.MismatchCount:#,0} dòng lệch – dán vào Zalo hoặc email để báo chủ cửa hàng.", Title);
        }
    }

    /// <summary>"Chênh lệch kiểm kê (2 SP):\nSP001 – Bia 333 (lon): sổ sách 24, thực tế 22, thiếu 2 → −16.000 ₫…"</summary>
    public string MismatchText()
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Chênh lệch kiểm kê ({Sheet.MismatchCount:#,0} SP):").AppendLine();
        foreach (var line in Sheet.Lines.Where(l => l.Variance is { } v && v != 0))
        {
            var variance = line.Variance!.Value;
            var word = variance < 0 ? "thiếu" : "thừa";
            text.Append(CultureInfo.InvariantCulture,
                $"{line.ProductCode} – {line.ProductName} ({line.Unit}): sổ sách {Qty(line.Recorded)}, thực tế {Qty(line.Counted!.Value)}, {word} {Qty(Math.Abs(variance))} → {Signed(line.VarianceValue)}")
                .AppendLine();
        }

        text.Append(CultureInfo.InvariantCulture,
            $"Thiếu {Signed(Sheet.ShortageValue)} · thừa {Signed(Sheet.SurplusValue)} · chênh lệch ròng {Signed(Sheet.NetVarianceValue)}");
        if (Sheet.Note is { } note)
        {
            text.AppendLine().Append("Ghi chú: ").Append(note);
        }

        return text.ToString();
    }

    /// <summary>
    /// "Hoàn tất kiểm kê" (F9): re-reads book quantities (a sale or receipt while counting is named in the question, and
    /// the variances are recomputed), asks, saves, and reports the slip. True when the count was saved.
    /// </summary>
    public async Task<bool> CompleteAsync()
    {
        if (_busy || Saved is not null)
        {
            return false;
        }

        if (Sheet.Blocker is { } blocker)
        {
            _message = (blocker, Tone.Danger);
            Render();
            return false;
        }

        _busy = true;
        _message = ("Đang kiểm tra tồn kho hiện tại…", Tone.Muted);
        Render();
        try
        {
            var current = await UseAsync<IInventoryService, Result<IReadOnlyList<StockItem>>>(inventory => inventory.GetStockListAsync());
            if (!ViewAlive)
            {
                return false;
            }

            if (current.IsFailure)
            {
                _message = ($"Không đọc được tồn kho hiện tại: {current.Error.Message}", Tone.Danger);
                return false;
            }

            var changes = Sheet.RefreshRecorded(current.Value);
            _message = null;
            Render();
            if (!View.Confirm(ConfirmText(changes), Title, "Hoàn tất kiểm kê"))
            {
                return false;
            }

            var request = Sheet.BuildRequest();
            if (request.IsFailure)
            {
                _message = (request.Error.Message, Tone.Danger);
                return false;
            }

            var result = await UseAsync<IInventoryService, Result<StockCountResult>>(inventory => inventory.CountAsync(request.Value));
            if (!ViewAlive)
            {
                return result.IsSuccess;
            }

            if (result.IsFailure)
            {
                _message = (result.Error.Message, Tone.Danger);
                return false;
            }

            Saved = result.Value;
            View.ShowInfo(SavedText(result.Value), Title);
            return true;
        }
        finally
        {
            _busy = false;
            if (ViewAlive)
            {
                Render();
            }
        }
    }

    /// <summary>Asked when the window is closing; false keeps it open (counted lines would be lost).</summary>
    public bool CanClose()
    {
        if (Saved is not null || Sheet.CountedCount == 0)
        {
            return true;
        }

        return View.Confirm(
            $"Phiếu kiểm kê có {Sheet.CountedCount:#,0} sản phẩm đã đếm nhưng chưa hoàn tất. Đóng và bỏ phiếu?",
            Title,
            "Bỏ phiếu",
            danger: true);
    }

    public static string SavedText(StockCountResult count)
    {
        ArgumentNullException.ThrowIfNull(count);
        return $"Đã lưu phiếu kiểm kê {count.Code}.\n\n"
            + $"{count.Lines.Count:#,0} sản phẩm, lệch {count.MismatchCount:#,0}.\n"
            + $"Thiếu: {Signed(count.ShortageValue)}\nThừa: {Signed(count.SurplusValue)}\nChênh lệch ròng: {Signed(count.NetVarianceValue)}";
    }

    private string ConfirmText(IReadOnlyList<StockCountBookChange> changes)
    {
        var sheet = Sheet;
        var text = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"Hoàn tất kiểm kê {sheet.CountedCount:#,0} sản phẩm?\n\n")
            .Append(CultureInfo.InvariantCulture, $"Lệch {sheet.MismatchCount:#,0} sản phẩm · thiếu {Signed(sheet.ShortageValue)} · thừa {Signed(sheet.SurplusValue)}.\n")
            .Append("Tồn kho của các sản phẩm đã đếm sẽ được đặt bằng số thực tế.");
        if (changes.Count > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n\n⚠ {changes.Count:#,0} sản phẩm đã thay đổi tồn từ lúc mở phiếu (bán hàng / nhập hàng trong khi đếm):");
            foreach (var change in changes.Take(5))
            {
                text.Append(CultureInfo.InvariantCulture,
                    $"\n• {change.Line.ProductName}: sổ sách {Qty(change.Before)} → {Qty(change.After)} {change.Line.Unit}");
            }

            if (changes.Count > 5)
            {
                text.Append(CultureInfo.InvariantCulture, $"\n• … và {changes.Count - 5:#,0} sản phẩm khác");
            }

            text.Append("\nNếu đã đếm trước khi bán, hãy đếm lại các sản phẩm này.");
        }

        if (sheet.Warning is { } warning)
        {
            text.Append("\n\n").Append(warning);
        }

        return text.ToString();
    }

    private void AfterAdd()
    {
        if (Filter is StockCountFilter.Mismatch or StockCountFilter.Matched)
        {
            Filter = StockCountFilter.All; // new lines are uncounted: show them
            Revision++;
        }

        if (Selected is null && Sheet.NextUncounted(null) is { } first)
        {
            Selected = first;
        }

        KeepSelectionVisible();
        Render();
    }

    /// <summary>Selects <paramref name="line"/>, widening the filter when it would hide it (a scan counts any product).</summary>
    private void ShowLine(StockCountSheetLine line)
    {
        if (!Matches(line))
        {
            Filter = StockCountFilter.All;
            Revision++;
        }

        Selected = line;
    }

    /// <summary>When the selected line no longer matches the filter, selects the next visible one (or the first).</summary>
    private void KeepSelectionVisible()
    {
        if (Selected is { } line && Sheet.Lines.Contains(line) && Matches(line))
        {
            return;
        }

        var visible = VisibleLines;
        if (visible.Count == 0)
        {
            Selected = null;
            return;
        }

        var index = Selected is null ? -1 : Sheet.Lines.ToList().IndexOf(Selected);
        Selected = visible.FirstOrDefault(l => Sheet.Lines.ToList().IndexOf(l) > index) ?? visible[0];
    }

    private bool Matches(StockCountSheetLine line) => Filter switch
    {
        StockCountFilter.Uncounted => !line.IsCounted,
        StockCountFilter.Mismatch => line.Variance is { } v && v != 0,
        StockCountFilter.Matched => line.Variance == 0,
        _ => true,
    };

    private void Render()
    {
        if (ViewAlive)
        {
            View.Render();
        }
    }

    private static string Qty(decimal value) => StockCountSheet.FormatQty(value);

    private static string Signed(decimal value) => value > 0 ? "+" + Vnd.Format(value) : value < 0 ? "−" + Vnd.Format(-value) : Vnd.Format(0);
}
