using System.ComponentModel;
using GroceryPOS.UI.Controls.Drawing;
using GroceryPOS.UI.Controls.Forms.Core;

namespace GroceryPOS.UI.Controls.Forms;

/// <summary>
/// Vertical stack of controls for dialogs that are more than a list of fields (Kết ca): children are placed top to bottom
/// (<see cref="StackLayout"/>), stretched to the stack width unless added otherwise, and the stack's height follows its
/// content. A child that grows (a wrapped <see cref="FormNote"/>, a nested stack) or is hidden with
/// <see cref="SetItemVisible"/> re-lays out the stack, which in turn lets a <see cref="BaseEditDialog"/> resize the window.
/// </summary>
public class FormStack : Panel
{
    private readonly List<Entry> _entries = new();
    private int _gap = 8;
    private bool _arranging;

    public FormStack()
    {
        TabStop = false;
        Height = 0;
    }

    /// <summary>Space between two visible items at 96 DPI.</summary>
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
    /// Adds <paramref name="control"/> below the previous item and returns it. With <paramref name="stretch"/> false it
    /// keeps its own width and sits on the <paramref name="alignment"/> side; <paramref name="gapBefore"/> (96 DPI)
    /// overrides <see cref="Gap"/> above it (e.g. 2 between a caption and its field).
    /// </summary>
    public T Add<T>(T control, bool stretch = true, StackAlignment alignment = StackAlignment.Left, int? gapBefore = null)
        where T : Control
    {
        ArgumentNullException.ThrowIfNull(control);
        _entries.Add(new Entry(control, stretch, alignment, gapBefore) { Visible = true });
        Controls.Add(control);
        control.SizeChanged += (_, _) => Arrange();
        Arrange();
        return control;
    }

    /// <summary>
    /// Shows or hides an item; a hidden item takes no space. Use this instead of <see cref="Control.Visible"/>, which reads
    /// false for every child until the window is shown.
    /// </summary>
    public void SetItemVisible(Control control, bool visible)
    {
        var entry = _entries.FirstOrDefault(e => e.Control == control)
            ?? throw new ArgumentException("The control is not an item of this stack.", nameof(control));
        if (entry.Visible == visible && control.Visible == visible)
        {
            return;
        }

        entry.Visible = visible;
        control.Visible = visible;
        Arrange();
    }

    /// <summary>Whether <paramref name="control"/> is shown in the stack (as set with <see cref="SetItemVisible"/>).</summary>
    public bool IsItemVisible(Control control) => _entries.FirstOrDefault(e => e.Control == control)?.Visible ?? false;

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

    /// <summary>Re-places the items and fits the height; called automatically when an item or the width changes.</summary>
    public void Arrange()
    {
        if (_arranging)
        {
            return;
        }

        _arranging = true;
        SuspendLayout();
        try
        {
            StackPlacement placement;
            var pass = 0;
            bool changed;
            do
            {
                // Stretched items first get the stack width, so text that wraps at that width reports its real height.
                foreach (var entry in _entries.Where(e => e.Visible && e.Stretch && e.Control.Width != Width))
                {
                    entry.Control.Width = Width;
                }

                var items = _entries.Select(e => new StackItem(
                    e.Control.Size,
                    e.Visible,
                    e.Stretch,
                    e.Alignment,
                    e.GapBefore is { } g ? this.ScaleDpi(g) : null)).ToList();
                placement = StackLayout.Arrange(items, Width, this.ScaleDpi(_gap));
                changed = false;
                for (var i = 0; i < _entries.Count; i++)
                {
                    if (!_entries[i].Visible)
                    {
                        continue;
                    }

                    var control = _entries[i].Control;
                    var heightBefore = control.Height;
                    var bounds = placement.Items[i];
                    control.Bounds = bounds with { Height = control.Height };
                    changed |= control.Height != heightBefore;
                }
            }
            while (changed && ++pass < 3);

            if (Height != placement.Height)
            {
                Height = placement.Height;
            }
        }
        finally
        {
            ResumeLayout(false);
            _arranging = false;
        }
    }

    private sealed record Entry(Control Control, bool Stretch, StackAlignment Alignment, int? GapBefore)
    {
        public bool Visible { get; set; }
    }
}
