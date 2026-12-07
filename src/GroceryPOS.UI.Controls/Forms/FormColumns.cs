using System.ComponentModel;
using GroceryPOS.UI.Controls.Drawing;
using GroceryPOS.UI.Controls.Forms.Core;

namespace GroceryPOS.UI.Controls.Forms;

/// <summary>
/// Two <see cref="FormStack"/> columns side by side (e.g. Kết ca: count sheet left, reconciliation right). The split
/// follows <see cref="LeftPercent"/> (<see cref="StackLayout.SplitColumns"/>) and the height is that of the taller
/// column, so the dialog grows with whichever side needs more room.
/// </summary>
public class FormColumns : Panel
{
    private int _leftPercent = 50;
    private int _gap = 24;
    private bool _arranging;

    public FormColumns()
    {
        TabStop = false;
        LeftColumn = new FormStack();
        RightColumn = new FormStack();
        LeftColumn.SizeChanged += (_, _) => Arrange();
        RightColumn.SizeChanged += (_, _) => Arrange();
        Controls.AddRange([LeftColumn, RightColumn]);
        Arrange();
    }

    [Browsable(false)]
    public FormStack LeftColumn { get; }

    [Browsable(false)]
    public FormStack RightColumn { get; }

    /// <summary>Share of the width (after the gap) given to the left column.</summary>
    [Category("Layout")]
    [DefaultValue(50)]
    public int LeftPercent
    {
        get => _leftPercent;
        set
        {
            _leftPercent = Math.Clamp(value, 0, 100);
            Arrange();
        }
    }

    /// <summary>Space between the columns at 96 DPI.</summary>
    [Category("Layout")]
    [DefaultValue(24)]
    public int Gap
    {
        get => _gap;
        set
        {
            _gap = Math.Max(0, value);
            Arrange();
        }
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        Arrange();
    }

    private void Arrange()
    {
        if (_arranging || LeftColumn is null || RightColumn is null)
        {
            return;
        }

        _arranging = true;
        try
        {
            var split = StackLayout.SplitColumns(Width, this.ScaleDpi(_gap), _leftPercent);
            LeftColumn.Bounds = new Rectangle(0, 0, split.LeftWidth, LeftColumn.Height);
            RightColumn.Bounds = new Rectangle(split.RightLeft, 0, split.RightWidth, RightColumn.Height);
            var height = Math.Max(LeftColumn.Height, RightColumn.Height);
            if (Height != height)
            {
                Height = height;
            }
        }
        finally
        {
            _arranging = false;
        }
    }
}
