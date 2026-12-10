using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Purchasing;
using GroceryPOS.UI.Controls.Buttons;
using GroceryPOS.UI.Controls.Display;
using GroceryPOS.UI.Controls.Display.Core;
using GroceryPOS.UI.Controls.Feedback;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Grids;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms.Purchasing;

/// <summary>
/// Shared layout of the read-only purchasing slips (Chi tiết phiếu nhập, Chi tiết phiếu trả hàng NCC): a status badge
/// and heading, a note on what the slip did to stock and debt, the facts in two columns, KPI cards, a status line and
/// the lines grid, then "Sao chép phiếu" / "Đóng (Esc)". Everything is docked or wraps (layout pass 2), so a long
/// supplier name or note, a narrow window or a large Windows text size never cuts anything off.
/// </summary>
internal abstract class SlipDetailForm : Form
{
    private readonly Func<string> _text;

    protected SlipDetailForm(
        string title,
        (string Text, Tone Tone)? status,
        string heading,
        (string Text, Tone Tone) notice,
        IReadOnlyList<SlipFact> facts,
        IReadOnlyList<SlipStat> stats,
        IReadOnlyList<string> glyphs,
        (string Text, Tone Tone) summary,
        ModernDataGrid grid,
        Func<string> text)
    {
        _text = text;
        Text = title;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ClientSize = new Size(1100, 660);
        MinimumSize = new Size(720, 520);
        Padding = new Padding(20, 16, 20, 16);
        KeyPreview = true;

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        if (status is { } s)
        {
            var badge = new ModernBadge { Text = s.Text, Kind = s.Tone.ToBadgeKind(), Margin = new Padding(0, 6, 12, 4) };
            top.Controls.Add(badge);
        }

        var headingNote = new FormNote { Dock = DockStyle.Top, FontRole = FontRole.Title, TextStyle = FontStyle.Bold, Text = heading };
        var noticeNote = new FormNote { Dock = DockStyle.Top };
        noticeNote.Set(notice.Text, notice.Tone.ToNoteTone());

        var columns = new FormColumns { Dock = DockStyle.Top, LeftPercent = 50, Gap = 28 };
        var half = (facts.Count + 1) / 2;
        for (var i = 0; i < facts.Count; i++)
        {
            var column = i < half ? columns.LeftColumn : columns.RightColumn;
            column.Gap = 4;
            column.Add(new FormInfoRow
            {
                Caption = facts[i].Caption,
                Value = facts[i].Value,
                ValueTone = facts[i].Tone.ToNoteTone(),
                CaptionWidth = 130,
            });
        }

        var cards = new StatCardRow { Padding = new Padding(0, 12, 0, 8) };
        cards.AddCards(stats.Select((stat, i) => Card(stat, i < glyphs.Count ? glyphs[i] : Glyphs.Calculator)).ToArray());

        var summaryNote = new FormNote { Dock = DockStyle.Top };
        summaryNote.Set(summary.Text, summary.Tone.ToNoteTone());

        grid.Dock = DockStyle.Fill;

        var close = new ModernButton { Text = "Đóng (Esc)", Variant = ButtonVariant.Secondary, Dock = DockStyle.Right, AutoFitWidth = true, DialogResult = DialogResult.Cancel };
        var copy = new ModernButton { Text = "Sao chép phiếu", Variant = ButtonVariant.Secondary, IconGlyph = Glyphs.Copy, Dock = DockStyle.Left, AutoFitWidth = true };
        copy.Click += (_, _) => CopySlip();
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(0, 12, 0, 0) };
        footer.Controls.Add(close);
        footer.Controls.Add(copy);
        CancelButton = close;

        // Docked controls are laid out in reverse order of addition: the grid fills what the top rows leave.
        Controls.Add(grid);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 6 });
        Controls.Add(summaryNote);
        Controls.Add(cards);
        Controls.Add(columns);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 10 });
        Controls.Add(noticeNote);
        Controls.Add(new Panel { Dock = DockStyle.Top, Height = 4 });
        Controls.Add(headingNote);
        Controls.Add(top);
        Controls.Add(footer);

        KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.C && ActiveControl is not TextBoxBase)
            {
                e.SuppressKeyPress = true;
                CopySlip();
            }
        };
        Load += (_, _) => ThemeManager.Track(this);
    }

    /// <summary>Colours a text cell of <paramref name="grid"/> by the tone <paramref name="toneOf"/> gives its row.</summary>
    protected static void ColorColumn<TRow>(ModernDataGrid grid, string property, Func<TRow, Tone> toneOf)
    {
        grid.InnerGrid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex >= 0
                && grid.InnerGrid.Columns[e.ColumnIndex].DataPropertyName == property
                && grid.InnerGrid.Rows[e.RowIndex].DataBoundItem is TRow row
                && toneOf(row) is var tone and not Tone.Normal)
            {
                e.CellStyle!.ForeColor = tone.ToColor(ThemeManager.Current.Colors);
            }
        };
    }

    private void CopySlip()
    {
        try
        {
            Clipboard.SetText(_text());
            Toaster.Success(this, "Đã sao chép phiếu – dán vào Zalo hoặc email để đối chiếu với nhà cung cấp.");
        }
        catch (System.Runtime.InteropServices.ExternalException ex)
        {
            Toaster.Error(this, $"Không sao chép được: {ex.Message}");
        }
    }

    private static StatCard Card(SlipStat stat, string glyph) => new()
    {
        Caption = stat.Caption,
        Value = stat.Value,
        Note = stat.Note,
        Glyph = glyph,
        Accent = stat.Tone is Tone.Normal or Tone.Muted ? BadgeKind.Neutral : stat.Tone.ToBadgeKind(),
        Margin = new Padding(0, 0, 16, 0),
    };
}
