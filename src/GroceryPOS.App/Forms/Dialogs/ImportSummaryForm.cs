using GroceryPOS.Application.Catalog;
using GroceryPOS.Presentation.Catalog;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.UI.Controls.Buttons;
using GroceryPOS.UI.Controls.Display;
using GroceryPOS.UI.Controls.Display.Core;
using GroceryPOS.UI.Controls.Feedback;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Grids;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Inputs;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms.Dialogs;

/// <summary>
/// Kết quả nhập Excel: a headline in the right tone, the counts as KPI cards, and every row's outcome – only the
/// failed rows by default when there are any, so a failure is never lost among hundreds of successful rows. The
/// failed rows can be copied to fix the file. State lives in the tested <see cref="ImportSummaryBoard"/>; the window
/// lays itself out with docking and wrapping rows (layout pass 2).
/// </summary>
internal sealed class ImportSummaryForm : Form
{
    private readonly ImportSummaryBoard _board;
    private readonly FormNote _showing;
    private readonly ModernDataGrid _grid;

    public ImportSummaryForm(ImportSummary summary)
    {
        _board = new ImportSummaryBoard(summary);
        Text = "Kết quả nhập Excel";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ClientSize = new Size(820, 560);
        MinimumSize = new Size(560, 440);
        Padding = new Padding(20, 16, 20, 16);

        var (headline, tone) = _board.Headline;
        var heading = new FormNote { Dock = DockStyle.Top, FontRole = FontRole.Title, TextStyle = FontStyle.Bold };
        heading.Set(headline, tone.ToNoteTone());

        var stats = new StatCardRow { Padding = new Padding(0, 12, 0, 8) };
        stats.AddCards(
            Stat("Tạo mới", _board.Created, Glyphs.Add, _board.Created > 0 ? BadgeKind.Success : BadgeKind.Neutral),
            Stat("Cập nhật", _board.Updated, Glyphs.Edit, _board.Updated > 0 ? BadgeKind.Info : BadgeKind.Neutral),
            Stat("Lỗi", _board.Failed, Glyphs.Delete, _board.Failed > 0 ? BadgeKind.Danger : BadgeKind.Neutral),
            Stat("Tổng số dòng", _board.Total, Glyphs.Package, BadgeKind.Neutral));

        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        if (_board.CanFilter)
        {
            var filter = new ModernSegmentedControl { Accent = SegmentAccent.Danger, Margin = new Padding(0, 0, 16, 8) };
            filter.SetItems([$"Dòng lỗi ({_board.Failed:#,0})", $"Tất cả ({_board.Total:#,0})"], _board.ShowFailedOnly ? 0 : 1);
            filter.Size = filter.GetPreferredSize(Size.Empty);
            filter.SelectedIndexChanged += (_, _) =>
            {
                _board.ShowFailedOnly = filter.SelectedIndex == 0;
                ShowRows();
            };
            toolbar.Controls.Add(filter);
        }

        _showing = new FormNote { Dock = DockStyle.Top, Tone = NoteTone.Muted };

        _grid = new ModernDataGrid { Dock = DockStyle.Fill, ShowSearch = false, PageSize = 100, EmptyText = "Không có dòng dữ liệu nào." };
        _grid.AddNumberColumn(nameof(ImportSummaryRow.RowNumber), "Dòng", width: 70);
        _grid.AddTextColumn(nameof(ImportSummaryRow.Code), "Mã sản phẩm", width: 130, searchable: false);
        _grid.AddTextColumn(nameof(ImportSummaryRow.Outcome), "Kết quả", width: 110, searchable: false);
        _grid.AddTextColumn(nameof(ImportSummaryRow.Message), "Chi tiết", searchable: false);
        _grid.InnerGrid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex >= 0
                && _grid.InnerGrid.Columns[e.ColumnIndex].DataPropertyName == nameof(ImportSummaryRow.Outcome)
                && _grid.InnerGrid.Rows[e.RowIndex].DataBoundItem is ImportSummaryRow row)
            {
                var colors = ThemeManager.Current.Colors;
                e.CellStyle!.ForeColor = row.Tone switch
                {
                    Tone.Danger => colors.Danger,
                    Tone.Success => colors.Success,
                    Tone.Info => colors.Primary,
                    Tone.Warning => colors.Warning,
                    _ => colors.TextPrimary,
                };
            }
        };

        var close = new ModernButton { Text = "Đóng", Variant = ButtonVariant.Primary, Dock = DockStyle.Right, AutoFitWidth = true, DialogResult = DialogResult.OK };
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(0, 12, 0, 0) };
        footer.Controls.Add(close);
        if (_board.CanCopyFailures)
        {
            var copy = new ModernButton { Text = "Sao chép dòng lỗi", Variant = ButtonVariant.Secondary, IconGlyph = Glyphs.Copy, Dock = DockStyle.Left, AutoFitWidth = true };
            copy.Click += (_, _) => CopyFailures();
            footer.Controls.Add(copy);
        }

        if (_board.PackReviews > 0)
        {
            var copyPacks = new ModernButton { Text = "Sao chép SP cần xem giá lốc/thùng", Variant = ButtonVariant.Secondary, IconGlyph = Glyphs.Copy, Dock = DockStyle.Left, AutoFitWidth = true };
            copyPacks.Click += (_, _) => CopyText(_board.PackReviewsText(), $"Đã sao chép {_board.PackReviews:#,0} sản phẩm cần xem lại giá lốc/thùng.");
            footer.Controls.Add(copyPacks);
        }

        AcceptButton = close;
        CancelButton = close;
        Controls.Add(_grid);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 6 });
        Controls.Add(_showing);
        Controls.Add(toolbar);
        Controls.Add(stats);
        Controls.Add(heading);
        Controls.Add(footer);

        ShowRows();
        Load += (_, _) => ThemeManager.Track(this);
    }

    private void ShowRows()
    {
        _showing.Text = _board.Showing;
        _grid.SetItems(_board.Rows.ToList());
    }

    private void CopyFailures() =>
        CopyText(_board.FailuresText(), $"Đã sao chép {_board.Failed:#,0} dòng lỗi – dán vào Excel hoặc Zalo để sửa.");

    private void CopyText(string text, string done)
    {
        try
        {
            Clipboard.SetText(text);
            Toaster.Success(this, done);
        }
        catch (System.Runtime.InteropServices.ExternalException ex)
        {
            Toaster.Error(this, $"Không sao chép được: {ex.Message}");
        }
    }

    private static StatCard Stat(string caption, int value, string glyph, BadgeKind accent) => new()
    {
        Caption = caption,
        Glyph = glyph,
        Accent = accent,
        Value = value.ToString("#,0", GroceryPOS.Application.Formatting.Vnd.Culture),
        Margin = new Padding(0, 0, 16, 0),
    };
}
