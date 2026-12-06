using System.Drawing;
using GroceryPOS.UI.Controls.Forms.Core;

namespace GroceryPOS.UI.Controls.Tests;

public sealed class DialogFooterLayoutTests
{
    private static readonly Size Cancel = new(100, 40);
    private static readonly Size Save = new(120, 40);

    [Fact]
    public void Save_and_cancel_are_right_aligned_on_one_row()
    {
        var footer = DialogFooterLayout.Arrange(24, 400, 300, [], Cancel, Save);

        Assert.Equal(new Rectangle(304, 300, 120, 40), footer.Save);
        Assert.Equal(new Rectangle(196, 300, 100, 40), footer.Cancel);
        Assert.Equal(340, footer.Bottom);
        Assert.Equal(1, footer.Rows);
    }

    [Fact]
    public void Hidden_save_puts_cancel_at_the_right_edge()
    {
        var footer = DialogFooterLayout.Arrange(24, 400, 300, [], Cancel, null);

        Assert.Null(footer.Save);
        Assert.Equal(new Rectangle(324, 300, 100, 40), footer.Cancel);
    }

    [Fact]
    public void Extras_that_fit_share_the_row_left_aligned()
    {
        var footer = DialogFooterLayout.Arrange(24, 400, 300, [new Size(110, 40)], Cancel, Save);

        Assert.Equal(new Rectangle(24, 300, 110, 40), footer.Extras[0]);
        Assert.Equal(300, footer.Cancel.Top);
        Assert.Equal(1, footer.Rows);
    }

    [Fact]
    public void Extras_that_do_not_fit_beside_the_actions_move_to_a_row_above()
    {
        // 190 + 8 + 160 = 358 of 400 → no room for Hủy / Lưu (228) on the same row.
        var footer = DialogFooterLayout.Arrange(24, 400, 300, [new Size(190, 40), new Size(160, 40)], Cancel, Save);

        Assert.Equal(new Rectangle(24, 300, 190, 40), footer.Extras[0]);
        Assert.Equal(new Rectangle(222, 300, 160, 40), footer.Extras[1]);
        Assert.Equal(348, footer.Cancel.Top);
        Assert.Equal(348, footer.Save!.Value.Top);
        Assert.Equal(388, footer.Bottom);
        Assert.Equal(2, footer.Rows);
    }

    [Fact]
    public void Extras_wrap_within_the_width_and_the_actions_join_the_last_row_when_they_fit()
    {
        // Row 1: 190 + 160 (358); row 2: 170 + Đóng 100 → 278 ≤ 400, so Đóng shares row 2.
        var footer = DialogFooterLayout.Arrange(0, 400, 0, [new Size(190, 40), new Size(160, 40), new Size(170, 40)], Cancel, null);

        Assert.Equal(new Rectangle(0, 0, 190, 40), footer.Extras[0]);
        Assert.Equal(new Rectangle(198, 0, 160, 40), footer.Extras[1]);
        Assert.Equal(new Rectangle(0, 48, 170, 40), footer.Extras[2]);
        Assert.Equal(new Rectangle(300, 48, 100, 40), footer.Cancel);
        Assert.Equal(88, footer.Bottom);
        Assert.Equal(2, footer.Rows);
    }

    [Fact]
    public void No_button_ever_overlaps_or_leaves_the_content_area()
    {
        Size[] extras = [new(230, 40), new(180, 40), new(210, 40)];
        foreach (var width in new[] { 260, 340, 480, 640, 900 })
        {
            var footer = DialogFooterLayout.Arrange(24, width, 0, extras, new Size(110, 40), new Size(240, 40));
            var all = footer.Extras.Append(footer.Cancel).Append(footer.Save!.Value).ToList();
            foreach (var r in all)
            {
                Assert.InRange(r.Left, 24, 24 + width);
                Assert.True(r.Right <= 24 + width || r.Width > width, $"{r} leaves width {width}");
            }

            for (var i = 0; i < all.Count; i++)
            {
                for (var j = i + 1; j < all.Count; j++)
                {
                    Assert.False(all[i].IntersectsWith(all[j]), $"{all[i]} overlaps {all[j]} at width {width}");
                }
            }

            Assert.Equal(all.Max(r => r.Bottom), footer.Bottom);
        }
    }

    [Fact]
    public void A_taller_action_row_sets_the_bottom()
    {
        var footer = DialogFooterLayout.Arrange(0, 600, 10, [new Size(100, 36)], new Size(100, 44), new Size(100, 40));

        Assert.Equal(54, footer.Bottom);
    }

    [Fact]
    public void Too_narrow_for_both_actions_stacks_cancel_above_save()
    {
        var footer = DialogFooterLayout.Arrange(0, 260, 0, [], new Size(110, 40), new Size(240, 40));

        Assert.Equal(new Rectangle(150, 0, 110, 40), footer.Cancel);
        Assert.Equal(new Rectangle(20, 48, 240, 40), footer.Save);
        Assert.Equal(88, footer.Bottom);
        Assert.Equal(2, footer.Rows);
    }
}
