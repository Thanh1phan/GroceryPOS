using System.Drawing.Drawing2D;
using GroceryPOS.Application.Payments;

namespace GroceryPOS.App.Printing;

/// <summary>Draws a <see cref="QrMatrix"/> black on white, on screen and on paper.</summary>
internal static class QrPainter
{
    /// <summary>On screen: every square is a whole number of pixels (sharp edges), the code centred on a white card.</summary>
    public static void Draw(Graphics graphics, QrMatrix code, Rectangle bounds)
    {
        graphics.FillRectangle(Brushes.White, bounds);
        var module = Math.Min(bounds.Width, bounds.Height) / code.Size;
        if (module < 1)
        {
            return; // too small to be scanned anyway
        }

        var left = bounds.X + ((bounds.Width - (module * code.Size)) / 2);
        var top = bounds.Y + ((bounds.Height - (module * code.Size)) / 2);
        foreach (var (x, y, length) in code.Runs())
        {
            graphics.FillRectangle(Brushes.Black, left + (x * module), top + (y * module), length * module, module);
        }
    }

    /// <summary>On paper, in the page's own units.</summary>
    public static void Print(Graphics graphics, QrMatrix code, float left, float top, float size)
    {
        var state = graphics.Save();
        graphics.SmoothingMode = SmoothingMode.None;
        var module = size / code.Size;
        foreach (var (x, y, length) in code.Runs())
        {
            graphics.FillRectangle(Brushes.Black, left + (x * module), top + (y * module), length * module, module);
        }

        graphics.Restore(state);
    }
}
