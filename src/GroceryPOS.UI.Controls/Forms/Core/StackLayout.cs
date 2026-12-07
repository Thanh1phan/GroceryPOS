using System.Drawing;

namespace GroceryPOS.UI.Controls.Forms.Core;

/// <summary>Horizontal placement of an item inside a <see cref="StackLayout"/> column that it does not stretch across.</summary>
public enum StackAlignment
{
    Left,
    Right,
}

/// <summary>One item of a vertical stack.</summary>
/// <param name="Size">Current size of the item; only the height is used when it stretches.</param>
/// <param name="Visible">Hidden items take no space and no gap.</param>
/// <param name="Stretch">True: the item takes the whole stack width. False: it keeps its own width (capped at the stack width).</param>
/// <param name="Alignment">Side a non-stretched item sits on.</param>
/// <param name="GapBefore">Space above the item; null uses the stack's default gap. Ignored for the first visible item.</param>
public sealed record StackItem(Size Size, bool Visible = true, bool Stretch = true, StackAlignment Alignment = StackAlignment.Left, int? GapBefore = null);

/// <summary>Result of <see cref="StackLayout.Arrange"/>: bounds per item (empty for hidden ones) and the total height.</summary>
public sealed record StackPlacement(IReadOnlyList<Rectangle> Items, int Height);

/// <summary>One cell of a <see cref="StackLayout.Distribute"/> row: a share of the free width, or a fixed width when <paramref name="Weight"/> is 0.</summary>
public sealed record RowCell(int Weight, int FixedWidth = 0);

/// <summary>Result of <see cref="StackLayout.SplitColumns"/>.</summary>
public sealed record ColumnSplit(int LeftWidth, int RightLeft, int RightWidth);

/// <summary>
/// Pure layout math behind <c>FormStack</c>, <c>FormColumns</c> and <c>FormCellRow</c>: dialogs built
/// from these size themselves from their content (wrapped text, large Windows text size) instead of hard-coded positions.
/// </summary>
public static class StackLayout
{
    /// <summary>Places the items top to bottom inside <paramref name="width"/>, <paramref name="gap"/> pixels apart.</summary>
    public static StackPlacement Arrange(IReadOnlyList<StackItem> items, int width, int gap)
    {
        ArgumentNullException.ThrowIfNull(items);
        width = Math.Max(0, width);
        gap = Math.Max(0, gap);
        var placed = new Rectangle[items.Count];
        var y = 0;
        var first = true;
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (!item.Visible)
            {
                placed[i] = Rectangle.Empty;
                continue;
            }

            if (!first)
            {
                y += Math.Max(0, item.GapBefore ?? gap);
            }

            first = false;
            var itemWidth = item.Stretch ? width : Math.Min(Math.Max(0, item.Size.Width), width);
            var x = !item.Stretch && item.Alignment == StackAlignment.Right ? width - itemWidth : 0;
            var height = Math.Max(0, item.Size.Height);
            placed[i] = new Rectangle(x, y, itemWidth, height);
            y += height;
        }

        return new StackPlacement(placed, y);
    }

    /// <summary>
    /// Splits <paramref name="width"/> into fixed-width cells and weighted shares of what is left, <paramref name="gap"/>
    /// pixels apart. Returns the left offset and width of each cell; rounding leftovers go to the last weighted cell so the
    /// row always ends exactly at <paramref name="width"/>. Fixed cells that do not fit leave the weighted cells at 0.
    /// </summary>
    public static IReadOnlyList<(int Left, int Width)> Distribute(int width, int gap, IReadOnlyList<RowCell> cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        if (cells.Count == 0)
        {
            return [];
        }

        width = Math.Max(0, width);
        gap = Math.Max(0, gap);
        var fixedTotal = cells.Where(c => c.Weight <= 0).Sum(c => Math.Max(0, c.FixedWidth));
        var free = Math.Max(0, width - fixedTotal - (gap * (cells.Count - 1)));
        var weightTotal = cells.Where(c => c.Weight > 0).Sum(c => c.Weight);
        var lastWeighted = -1;
        for (var i = cells.Count - 1; i >= 0; i--)
        {
            if (cells[i].Weight > 0)
            {
                lastWeighted = i;
                break;
            }
        }

        var widths = new int[cells.Count];
        var given = 0;
        for (var i = 0; i < cells.Count; i++)
        {
            if (cells[i].Weight <= 0)
            {
                widths[i] = Math.Max(0, cells[i].FixedWidth);
            }
            else if (i == lastWeighted)
            {
                widths[i] = free - given;
            }
            else
            {
                widths[i] = (int)((long)free * cells[i].Weight / weightTotal);
                given += widths[i];
            }
        }

        var result = new (int, int)[cells.Count];
        var x = 0;
        for (var i = 0; i < cells.Count; i++)
        {
            result[i] = (x, widths[i]);
            x += widths[i] + gap;
        }

        return result;
    }

    /// <summary>
    /// Two columns side by side: the left one takes <paramref name="leftPercent"/> of the width left after the gap but
    /// never less than <paramref name="minLeft"/> nor so much that the right one gets less than <paramref name="minRight"/>
    /// (the right minimum wins when both cannot be met).
    /// </summary>
    public static ColumnSplit SplitColumns(int width, int gap, int leftPercent, int minLeft = 0, int minRight = 0)
    {
        width = Math.Max(0, width);
        gap = Math.Max(0, gap);
        var available = Math.Max(0, width - gap);
        var left = available * Math.Clamp(leftPercent, 0, 100) / 100;
        left = Math.Max(left, Math.Min(minLeft, available));
        left = Math.Min(left, Math.Max(0, available - minRight));
        return new ColumnSplit(left, left + gap, available - left);
    }
}
