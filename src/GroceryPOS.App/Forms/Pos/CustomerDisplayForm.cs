using GroceryPOS.App.Printing;
using GroceryPOS.Application.Sales;
using GroceryPOS.Presentation.Sales;
using GroceryPOS.UI.Controls.Display.Core;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms.Pos;

/// <summary>
/// Màn hình khách: a second window facing the customer with the last scanned item, the newest lines and the amount
/// to pay in very large type. Opens full screen on a second monitor when there is one, otherwise as a normal
/// window the cashier can drag (double-click or F11 toggles full screen on the monitor it is on, Esc leaves it).
/// Only paints the <see cref="CustomerDisplayScene"/> composed for its size from <see cref="CustomerDisplayState"/>,
/// so text grows with the screen and nothing overlaps; it never takes focus from the counter.
/// </summary>
internal sealed class CustomerDisplayForm : Form, IThemeable
{
    private const TextFormatFlags BaseFlags =
        TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

    private CustomerDisplayState _state = CustomerDisplayState.Welcome(string.Empty);
    private CustomerDisplayScene? _scene;
    private Theme _theme = ThemeManager.Current;
    private Rectangle _windowedBounds;

    public CustomerDisplayForm()
    {
        Text = "Màn hình khách – GroceryPOS";
        ShowInTaskbar = true;
        StartPosition = FormStartPosition.Manual;
        MinimumSize = new Size(480, 320);
        DoubleBuffered = true;
        ResizeRedraw = true;
        KeyPreview = true;

        PlaceOnScreen();
        Load += (_, _) => ThemeManager.Track(this);
        DoubleClick += (_, _) => ToggleFullScreen();
    }

    /// <summary>Never steal focus from the counter when shown or refreshed.</summary>
    protected override bool ShowWithoutActivation => true;

    private bool IsFullScreen => FormBorderStyle == FormBorderStyle.None;

    private float DpiScale => DeviceDpi / 96f;

    public void ApplyTheme(Theme theme)
    {
        _theme = theme;
        BackColor = theme.Colors.Background;
        Invalidate();
    }

    public void Render(CustomerDisplayState state)
    {
        _state = state;
        _scene = null;
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        _scene = null;
        base.OnResize(e);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        _scene = null;
        base.OnDpiChanged(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.F11 || (e.KeyCode == Keys.Escape && IsFullScreen))
        {
            ToggleFullScreen();
            e.Handled = true;
        }

        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var scale = DpiScale;
        _scene ??= CustomerDisplayScene.Compose(
            _state,
            (int)(ClientSize.Width / scale),
            (int)(ClientSize.Height / scale));

        var c = _theme.Colors;
        foreach (var fill in _scene.Fills)
        {
            using var brush = new SolidBrush(PaintColor(fill.Paint));
            e.Graphics.FillRectangle(brush, ToDevice(fill.Bounds, scale));
        }

        if (_scene.Qr is { } qr)
        {
            QrPainter.Draw(e.Graphics, qr.Code, ToDevice(qr.Bounds, scale));
        }

        foreach (var text in _scene.Texts)
        {
            var bounds = ToDevice(text.Bounds, scale);
            var style = text.Bold ? FontStyle.Bold : FontStyle.Regular;
            var size = text.MinFontSize < text.FontSize
                ? FitText.Choose(Candidates(text), s => Measure(text.Text, s, style), bounds.Width)
                : text.FontSize;
            TextRenderer.DrawText(
                e.Graphics,
                text.Text,
                ThemeFonts.GetSize(size, style),
                bounds,
                InkColor(text.Ink, c),
                BaseFlags | TextFormatFlags.EndEllipsis | Align(text.Align));
        }
    }

    private Color PaintColor(ScenePaint paint)
    {
        var c = _theme.Colors;
        return paint switch
        {
            ScenePaint.Header => c.Primary,
            ScenePaint.Panel => c.Surface,
            ScenePaint.Stripe => c.SurfaceAlt,
            ScenePaint.Highlight => ColorMath.Blend(c.Background, c.Primary, _theme.IsDark ? 0.28 : 0.14),
            _ => c.Background,
        };
    }

    private static Color InkColor(SceneInk ink, ColorTokens c) => ink switch
    {
        SceneInk.Muted => c.TextSecondary,
        SceneInk.Accent => c.Primary,
        SceneInk.OnHeader => c.OnPrimary,
        SceneInk.Success => c.Success,
        _ => c.TextPrimary,
    };

    private static TextFormatFlags Align(SceneAlign align) => align switch
    {
        SceneAlign.Center => TextFormatFlags.HorizontalCenter,
        SceneAlign.Right => TextFormatFlags.Right,
        _ => TextFormatFlags.Left,
    };

    /// <summary>From the full size down to the minimum in steps of about 8 %, on half points (bounded font cache).</summary>
    private static List<float> Candidates(SceneText text)
    {
        var sizes = new List<float>();
        var size = text.FontSize;
        while (size > text.MinFontSize)
        {
            sizes.Add(size);
            var next = MathF.Round(size * 0.92f * 2f) / 2f;
            size = next < size ? next : size - 0.5f;
        }

        sizes.Add(text.MinFontSize);
        return sizes;
    }

    private static int Measure(string text, float size, FontStyle style) =>
        TextRenderer.MeasureText(text, ThemeFonts.GetSize(size, style), Size.Empty, BaseFlags).Width;

    private static Rectangle ToDevice(SceneRect rect, float scale)
    {
        var left = (int)MathF.Round(rect.X * scale);
        var top = (int)MathF.Round(rect.Y * scale);
        return Rectangle.FromLTRB(left, top, (int)MathF.Round(rect.Right * scale), (int)MathF.Round(rect.Bottom * scale));
    }

    private void ToggleFullScreen()
    {
        if (IsFullScreen)
        {
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.Sizable;
            Bounds = _windowedBounds.IsEmpty ? DefaultWindowBounds(Screen.FromControl(this)) : _windowedBounds;
            return;
        }

        _windowedBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        WindowState = FormWindowState.Normal;
        FormBorderStyle = FormBorderStyle.None;
        Bounds = Screen.FromControl(this).Bounds;
    }

    private void PlaceOnScreen()
    {
        var second = Screen.AllScreens.FirstOrDefault(s => !s.Primary);
        if (second is not null)
        {
            FormBorderStyle = FormBorderStyle.None;
            Bounds = second.Bounds;
            return;
        }

        Bounds = DefaultWindowBounds(Screen.PrimaryScreen);
    }

    private static Rectangle DefaultWindowBounds(Screen? screen)
    {
        var area = screen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);
        var size = new Size(Math.Min(900, area.Width), Math.Min(600, area.Height));
        return new Rectangle(new Point(area.Right - size.Width - 24, area.Top + 24), size);
    }
}
