using System.ComponentModel;
using GroceryPOS.UI.Controls.Drawing;
using GroceryPOS.UI.Controls.Forms.Core;

namespace GroceryPOS.UI.Controls.Forms;

/// <summary>
/// One row of side-by-side cells (a count-sheet line "500.000 ₫ | [ 3 tờ ] | 1.500.000", a field with a button beside
/// it). Each cell takes a weighted share of the width or keeps its own width (<see cref="StackLayout.Distribute"/>);
/// the row is as tall as its tallest cell and the others are centred vertically, so a caption that wraps at a large
/// text size makes the row taller instead of being cut off.
/// </summary>
public class FormCellRow : Panel
{
    private readonly List<(Control Control, int Weight)> _cells = new();
    private int _gap = 8;
    private bool _arranging;

    public FormCellRow()
    {
        TabStop = false;
        Height = 0;
    }

    /// <summary>Space between two cells at 96 DPI.</summary>
    [Category("Layout")]
    [DefaultValue(8)]
    public int Gap
    {
        get => _gap;
        set
        {
            _gap = Math.Max(0, value);
            Arrange();
        }
    }

    /// <summary>
    /// Adds a cell to the right of the previous one: <paramref name="weight"/> &gt; 0 takes that share of the free width,
    /// 0 keeps the control's own width (a button sized to its caption).
    /// </summary>
    public T Add<T>(T control, int weight = 1)
        where T : Control
    {
        ArgumentNullException.ThrowIfNull(control);
        _cells.Add((control, Math.Max(0, weight)));
        Controls.Add(control);
        control.SizeChanged += (_, _) => Arrange();
        Arrange();
        return control;
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        Arrange();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Arrange();
    }

    private void Arrange()
    {
        if (_arranging || _cells.Count == 0)
        {
            return;
        }

        _arranging = true;
        SuspendLayout();
        try
        {
            var columns = StackLayout.Distribute(
                Width,
                this.ScaleDpi(_gap),
                _cells.Select(c => new RowCell(c.Weight, c.Weight > 0 ? 0 : c.Control.Width)).ToList());
            for (var i = 0; i < _cells.Count; i++)
            {
                var control = _cells[i].Control;
                if (control.Left != columns[i].Left || control.Width != columns[i].Width)
                {
                    control.SetBounds(columns[i].Left, control.Top, columns[i].Width, control.Height);
                }
            }

            // Heights are read after the widths are set: wrapped text knows its height only then.
            var height = _cells.Max(c => c.Control.Height);
            foreach (var (control, _) in _cells)
            {
                control.Top = (height - control.Height) / 2;
            }

            if (Height != height)
            {
                Height = height;
            }
        }
        finally
        {
            ResumeLayout(false);
            _arranging = false;
        }
    }
}
