using System.Drawing;

namespace GroceryPOS.UI.Controls.Forms.Core;

/// <summary>Result of <see cref="DialogFooterLayout.Arrange"/>: bounds of every footer button and the footer's bottom edge.</summary>
/// <param name="Extras">Bounds of the extra (left-aligned) buttons, in the order given.</param>
/// <param name="Cancel">Bounds of the cancel / close button.</param>
/// <param name="Save">Bounds of the save button; null when the dialog has none.</param>
/// <param name="Bottom">Bottom edge of the lowest footer row.</param>
/// <param name="Rows">Number of footer rows used.</param>
public sealed record DialogFooterPlacement(IReadOnlyList<Rectangle> Extras, Rectangle Cancel, Rectangle? Save, int Bottom, int Rows);

/// <summary>
/// Footer of an edit dialog: Hủy / Lưu right-aligned, extra buttons ("Bỏ giảm giá", "Mở thư mục log"…) left-aligned.
/// When the extras do not fit beside Hủy / Lưu they wrap onto rows above, so a long caption or a large Windows text
/// size never pushes a button past the window edge or on top of another.
/// </summary>
public static class DialogFooterLayout
{
    /// <param name="left">Left edge of the content area.</param>
    /// <param name="width">Width of the content area.</param>
    /// <param name="top">Top of the footer.</param>
    /// <param name="extras">Sizes of the extra buttons, left to right.</param>
    /// <param name="cancel">Size of the cancel button.</param>
    /// <param name="save">Size of the save button, or null when it is hidden (the cancel button then sits at the right edge).</param>
    /// <param name="gap">Horizontal space between two buttons.</param>
    /// <param name="rowGap">Vertical space between two footer rows.</param>
    public static DialogFooterPlacement Arrange(int left, int width, int top, IReadOnlyList<Size> extras, Size cancel, Size? save, int gap = 8, int rowGap = 8)
    {
        ArgumentNullException.ThrowIfNull(extras);
        gap = Math.Max(0, gap);
        rowGap = Math.Max(0, rowGap);
        width = Math.Max(0, width);
        var right = left + width;
        var actionsWidth = cancel.Width + (save is { } s ? gap + s.Width : 0);
        var actionsHeight = Math.Max(cancel.Height, save?.Height ?? 0);

        // Very narrow dialog: Hủy above Lưu, both right-aligned, instead of Hủy sticking out on the left.
        var stackActions = save is not null && actionsWidth > width;

        // Greedy wrap of the extras inside the content width.
        var rows = new List<List<int>>();
        var current = new List<int>();
        var used = 0;
        for (var i = 0; i < extras.Count; i++)
        {
            var needed = current.Count == 0 ? extras[i].Width : used + gap + extras[i].Width;
            if (current.Count > 0 && needed > width)
            {
                rows.Add(current);
                current = new List<int>();
                needed = extras[i].Width;
            }

            current.Add(i);
            used = needed;
        }

        if (current.Count > 0)
        {
            rows.Add(current);
        }

        // Hủy / Lưu share the last row of extras when they fit beside it, else take a row of their own.
        var shareLastRow = !stackActions && rows.Count > 0 && used + gap + actionsWidth <= width;

        var placed = new Rectangle[extras.Count];
        var y = top;
        for (var r = 0; r < rows.Count; r++)
        {
            var isLast = r == rows.Count - 1;
            var height = rows[r].Max(i => extras[i].Height);
            if (isLast && shareLastRow)
            {
                height = Math.Max(height, actionsHeight);
            }

            var x = left;
            foreach (var i in rows[r])
            {
                placed[i] = new Rectangle(x, y, extras[i].Width, extras[i].Height);
                x += extras[i].Width + gap;
            }

            if (!(isLast && shareLastRow))
            {
                y += height + rowGap;
            }
        }

        Rectangle? saveBounds = null;
        Rectangle cancelBounds;
        int bottom;
        if (stackActions)
        {
            cancelBounds = new Rectangle(right - cancel.Width, y, cancel.Width, cancel.Height);
            var saveTop = cancelBounds.Bottom + rowGap;
            saveBounds = new Rectangle(right - save!.Value.Width, saveTop, save.Value.Width, save.Value.Height);
            bottom = saveBounds.Value.Bottom;
            return new DialogFooterPlacement(placed, cancelBounds, saveBounds, bottom, rows.Count + 2);
        }

        var cancelRight = right;
        if (save is { } saveSize)
        {
            saveBounds = new Rectangle(right - saveSize.Width, y, saveSize.Width, saveSize.Height);
            cancelRight = saveBounds.Value.Left - gap;
        }

        cancelBounds = new Rectangle(cancelRight - cancel.Width, y, cancel.Width, cancel.Height);
        var lastRowHeight = actionsHeight;
        if (shareLastRow)
        {
            lastRowHeight = Math.Max(lastRowHeight, rows[^1].Max(i => extras[i].Height));
        }

        bottom = y + lastRowHeight;
        var rowCount = rows.Count + (shareLastRow ? 0 : 1);
        return new DialogFooterPlacement(placed, cancelBounds, saveBounds, bottom, rowCount);
    }
}
