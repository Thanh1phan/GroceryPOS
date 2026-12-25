using System.Text;
using GroceryPOS.Application.Catalog;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Presentation.Mvp;

namespace GroceryPOS.Presentation.Catalog;

/// <summary>One imported row as the result grid shows it.</summary>
public sealed record ImportSummaryRow(int RowNumber, string Code, string Outcome, Tone Tone, string Message);

/// <summary>
/// What the Kết quả nhập Excel window shows for an <see cref="ImportSummary"/>: a headline in the right tone, the
/// counts, the rows (only the failed ones by default when there are any, so a failure is never lost among hundreds of
/// successful rows) and the failed rows as text to copy back into the spreadsheet.
/// </summary>
public sealed class ImportSummaryBoard
{
    private readonly ImportSummary _summary;

    public ImportSummaryBoard(ImportSummary summary)
    {
        _summary = summary ?? throw new ArgumentNullException(nameof(summary));
        ShowFailedOnly = summary.Failed > 0 && summary.Rows.Count > summary.Failed;
    }

    public int Created => _summary.Created;

    public int Updated => _summary.Updated;

    public int Failed => _summary.Failed;

    public int Total => _summary.Rows.Count;

    /// <summary>True when the grid lists only failed rows ("Chỉ xem dòng lỗi").</summary>
    public bool ShowFailedOnly { get; set; }

    /// <summary>The filter only makes sense when there are failed and successful rows.</summary>
    public bool CanFilter => _summary.Failed > 0 && _summary.Rows.Count > _summary.Failed;

    public bool CanCopyFailures => _summary.Failed > 0;

    /// <summary>Updated products whose packs (lốc, thùng…) should be re-priced after the new selling price.</summary>
    public int PackReviews => _summary.PackReviews;

    /// <summary>Sentence added to the headline when some packs need a new price; empty otherwise.</summary>
    public string PackReviewNote
    {
        get
        {
            var afterPrice = _summary.Rows.Count(r => r.PackReview is { NeedsAttention: true });
            var typed = _summary.Rows.Count(r => r.UnitsWarning is not null);
            var notes = new List<string>();
            if (afterPrice > 0)
            {
                notes.Add($"{N(afterPrice)} sản phẩm đổi giá lẻ nhưng giá lốc/thùng chưa đổi theo");
            }

            if (typed > 0)
            {
                notes.Add($"{N(typed)} sản phẩm có giá lốc/thùng vừa nhập bị lỗ hoặc đắt hơn mua lẻ");
            }

            return notes.Count == 0
                ? string.Empty
                : $"{string.Join(", ", notes)} (dòng màu vàng) – mở Sản phẩm › Đơn vị quy đổi để xem lại.";
        }
    }

    /// <summary>Products whose packs (lốc, thùng…) were changed by the "Đơn vị quy đổi" column.</summary>
    public int UnitsChanged => _summary.UnitsChanged;

    public (string Text, Tone Tone) Headline
    {
        get
        {
            var (text, tone) = BaseHeadline;
            return PackReviewNote.Length == 0
                ? (text, tone)
                : (text + " " + PackReviewNote, tone == Tone.Success ? Tone.Warning : tone);
        }
    }

    /// <summary>Pack price reminders, one per line ("Dòng 3 · BIA01: Giá lẻ … xem lại giá thùng…"), for the clipboard.</summary>
    public string PackReviewsText() => string.Join(
        Environment.NewLine,
        _summary.Rows.Where(r => r.NeedsPackReview).OrderBy(r => r.RowNumber).Select(r => $"Dòng {r.RowNumber} · {r.Code}: {r.Message}"));

    private (string Text, Tone Tone) BaseHeadline
    {
        get
        {
            var done = _summary.Created + _summary.Updated;
            if (_summary.Rows.Count == 0)
            {
                return ("File không có dòng sản phẩm nào – kiểm tra lại sheet và dòng tiêu đề.", Tone.Warning);
            }

            if (_summary.Failed == 0)
            {
                var units = _summary.UnitsChanged > 0 ? $" (đổi đơn vị quy đổi {N(_summary.UnitsChanged)} sản phẩm)" : string.Empty;
                return ($"Đã nhập xong {N(done)} dòng: tạo mới {N(_summary.Created)}, cập nhật {N(_summary.Updated)}{units}.", Tone.Success);
            }

            if (done == 0)
            {
                return ($"Không nhập được dòng nào – cả {N(_summary.Failed)} dòng đều lỗi. Sửa file rồi nhập lại.", Tone.Danger);
            }

            return ($"Đã nhập {N(done)} dòng, {N(_summary.Failed)} dòng lỗi chưa được nhập. Sửa các dòng lỗi rồi nhập lại file – dòng đã nhập sẽ được cập nhật, không bị tạo trùng.", Tone.Warning);
        }
    }

    /// <summary>Text under the toolbar: what the grid is listing.</summary>
    public string Showing => ShowFailedOnly && CanFilter
        ? $"Đang xem {N(_summary.Failed)} dòng lỗi trên tổng {N(Total)} dòng."
        : $"Đang xem tất cả {N(Total)} dòng.";

    public IReadOnlyList<ImportSummaryRow> Rows =>
        _summary.Rows
            .Where(r => !(ShowFailedOnly && CanFilter) || r.Outcome == ImportRowOutcome.Failed)
            .OrderBy(r => r.Outcome == ImportRowOutcome.Failed ? 0 : r.NeedsPackReview ? 1 : 2)
            .ThenBy(r => r.RowNumber)
            .Select(r => new ImportSummaryRow(r.RowNumber, r.Code, OutcomeName(r.Outcome), r.NeedsPackReview ? Tone.Warning : ToneOf(r.Outcome), r.Message ?? string.Empty))
            .ToList();

    /// <summary>Failed rows, one per line ("Dòng 5 · SP001: Giá bán phải lớn hơn 0."), for the clipboard.</summary>
    public string FailuresText()
    {
        var text = new StringBuilder();
        foreach (var row in _summary.Rows.Where(r => r.Outcome == ImportRowOutcome.Failed).OrderBy(r => r.RowNumber))
        {
            var code = string.IsNullOrWhiteSpace(row.Code) ? "(chưa có mã)" : row.Code;
            text.Append("Dòng ").Append(row.RowNumber).Append(" · ").Append(code).Append(": ").AppendLine(row.Message ?? "Lỗi");
        }

        return text.ToString().TrimEnd();
    }

    public static string OutcomeName(ImportRowOutcome outcome) => outcome switch
    {
        ImportRowOutcome.Created => "Đã tạo",
        ImportRowOutcome.Updated => "Đã cập nhật",
        ImportRowOutcome.Failed => "Lỗi",
        _ => outcome.ToString(),
    };

    private static Tone ToneOf(ImportRowOutcome outcome) => outcome switch
    {
        ImportRowOutcome.Created => Tone.Success,
        ImportRowOutcome.Updated => Tone.Info,
        ImportRowOutcome.Failed => Tone.Danger,
        _ => Tone.Normal,
    };

    private static string N(int value) => value.ToString("#,0", Vnd.Culture);
}
