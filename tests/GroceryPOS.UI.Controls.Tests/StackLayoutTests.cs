using System.Drawing;
using GroceryPOS.UI.Controls.Forms.Core;

namespace GroceryPOS.UI.Controls.Tests;

public sealed class StackLayoutTests
{
    [Fact]
    public void Items_are_stacked_with_the_gap_and_stretched_to_the_width()
    {
        var placement = StackLayout.Arrange([new StackItem(new Size(50, 30)), new StackItem(new Size(80, 20))], 300, 8);

        Assert.Equal(new Rectangle(0, 0, 300, 30), placement.Items[0]);
        Assert.Equal(new Rectangle(0, 38, 300, 20), placement.Items[1]);
        Assert.Equal(58, placement.Height);
    }

    [Fact]
    public void Hidden_items_take_no_space_and_no_gap()
    {
        var placement = StackLayout.Arrange(
            [new StackItem(new Size(0, 30), Visible: false), new StackItem(new Size(0, 20)), new StackItem(new Size(0, 99), Visible: false), new StackItem(new Size(0, 10))],
            200,
            8);

        Assert.Equal(Rectangle.Empty, placement.Items[0]);
        Assert.Equal(0, placement.Items[1].Top); // first visible item has no gap above it
        Assert.Equal(Rectangle.Empty, placement.Items[2]);
        Assert.Equal(28, placement.Items[3].Top);
        Assert.Equal(38, placement.Height);
    }

    [Fact]
    public void Gap_before_overrides_the_default_gap()
    {
        var placement = StackLayout.Arrange([new StackItem(new Size(0, 20)), new StackItem(new Size(0, 30), GapBefore: 2)], 100, 12);

        Assert.Equal(22, placement.Items[1].Top);
    }

    [Fact]
    public void Non_stretched_items_keep_their_width_on_their_side_and_never_overflow()
    {
        var placement = StackLayout.Arrange(
            [
                new StackItem(new Size(80, 24), Stretch: false),
                new StackItem(new Size(80, 24), Stretch: false, Alignment: StackAlignment.Right),
                new StackItem(new Size(500, 24), Stretch: false, Alignment: StackAlignment.Right),
            ],
            300,
            0);

        Assert.Equal(new Rectangle(0, 0, 80, 24), placement.Items[0]);
        Assert.Equal(new Rectangle(220, 24, 80, 24), placement.Items[1]);
        Assert.Equal(new Rectangle(0, 48, 300, 24), placement.Items[2]);
    }

    [Fact]
    public void Empty_stack_has_no_height()
    {
        Assert.Equal(0, StackLayout.Arrange([], 300, 8).Height);
    }

    [Fact]
    public void Distribute_splits_the_free_width_by_weight_and_ends_at_the_row_edge()
    {
        // Count-sheet row: 3 / 3 / 4 of 376 − 2 gaps of 8 = 360 → 108, 108, 144.
        var cells = StackLayout.Distribute(376, 8, [new RowCell(3), new RowCell(3), new RowCell(4)]);

        Assert.Equal((0, 108), cells[0]);
        Assert.Equal((116, 108), cells[1]);
        Assert.Equal((232, 144), cells[2]);
        Assert.Equal(376, cells[2].Left + cells[2].Width);
    }

    [Fact]
    public void Distribute_gives_rounding_leftovers_to_the_last_weighted_cell()
    {
        var cells = StackLayout.Distribute(100, 0, [new RowCell(1), new RowCell(1), new RowCell(1)]);

        Assert.Equal([33, 33, 34], cells.Select(c => c.Width));
    }

    [Fact]
    public void Distribute_keeps_fixed_cells_at_their_width()
    {
        // Currency box beside a button sized to its caption.
        var cells = StackLayout.Distribute(320, 8, [new RowCell(1), new RowCell(0, 116)]);

        Assert.Equal((0, 196), cells[0]);
        Assert.Equal((204, 116), cells[1]);
    }

    [Fact]
    public void Distribute_never_gives_negative_widths_when_fixed_cells_do_not_fit()
    {
        var cells = StackLayout.Distribute(100, 8, [new RowCell(1), new RowCell(0, 150)]);

        Assert.Equal(0, cells[0].Width);
        Assert.Equal(150, cells[1].Width);
    }

    [Fact]
    public void Distribute_of_no_cells_is_empty()
    {
        Assert.Empty(StackLayout.Distribute(100, 8, []));
    }

    [Fact]
    public void Split_columns_by_percent_after_the_gap()
    {
        var split = StackLayout.SplitColumns(752, 28, 50);

        Assert.Equal(new ColumnSplit(362, 390, 362), split);
    }

    [Fact]
    public void Split_columns_respects_minimum_widths_right_minimum_first()
    {
        Assert.Equal(300, StackLayout.SplitColumns(500, 20, 30, minLeft: 300).LeftWidth);
        Assert.Equal(280, StackLayout.SplitColumns(500, 20, 90, minRight: 200).LeftWidth);
        Assert.Equal(180, StackLayout.SplitColumns(500, 20, 50, minLeft: 400, minRight: 300).LeftWidth);
    }

    [Fact]
    public void Split_columns_of_a_zero_width_is_empty()
    {
        Assert.Equal(new ColumnSplit(0, 10, 0), StackLayout.SplitColumns(0, 10, 50));
    }
}
