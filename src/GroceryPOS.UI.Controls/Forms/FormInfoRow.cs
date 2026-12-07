using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using GroceryPOS.UI.Controls.Drawing;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.UI.Controls.Forms;

/// <summary>
/// Read-only "caption: value" line for information dialogs (Thông tin phần mềm, summaries): a muted caption on the
/// left and the value wrapped on the right. Its height follows the wrapped caption or value, so a long folder path (or a
/// caption at a large Windows text size) takes two lines instead of being cut off, and a <see cref="BaseEditDialog"/> or
/// <see cref="FormStack"/> re-lays out when it grows. Money figures use <see cref="ValueAlignment"/> right.
/// </summary>
public class FormInfoRow : Panel, IThemeable
{
    private const int Gap = 8;

    private readonly FormNote _caption;
    private readonly FormNote _value;
    private int _captionWidth = 170;
    private int _maxCaptionPercent = 40;
    private bool _arranging;

    public FormInfoRow()
    {
        TabStop = false;
        _caption = new FormNote { Tone = NoteTone.Muted };
        _value = new FormNote();
        _caption.SizeChanged += (_, _) => Arrange();
        _value.SizeChanged += (_, _) => Arrange();
        Controls.AddRange([_caption, _value]);
        ApplyTheme(ThemeManager.Current);
        Arrange();
    }

    /// <summary>Caption on the left ("Thư mục dữ liệu").</summary>
    [Category("Appearance")]
    [AllowNull]
    public string Caption
    {
        get => _caption.Text;
        set => _caption.Text = value ?? string.Empty;
    }

    /// <summary>Value on the right; wraps at the row width.</summary>
    [Category("Appearance")]
    [AllowNull]
    public string Value
    {
        get => _value.Text;
        set => _value.Text = value;
    }

    [Category("Appearance")]
    [DefaultValue(NoteTone.Normal)]
    public NoteTone ValueTone
    {
        get => _value.Tone;
        set => _value.Tone = value;
    }

    /// <summary>Bold or regular value ("Tiền mặt thực đếm" in bold).</summary>
    [Category("Appearance")]
    [DefaultValue(FontStyle.Regular)]
    public FontStyle ValueTextStyle
    {
        get => _value.TextStyle;
        set => _value.TextStyle = value;
    }

    /// <summary>Left (default) or right alignment of the value; right lines up amounts of several rows.</summary>
    [Category("Appearance")]
    [DefaultValue(HorizontalAlignment.Left)]
    public HorizontalAlignment ValueAlignment
    {
        get => _value.TextAlign switch
        {
            ContentAlignment.TopRight => HorizontalAlignment.Right,
            ContentAlignment.TopCenter => HorizontalAlignment.Center,
            _ => HorizontalAlignment.Left,
        };
        set => _value.TextAlign = value switch
        {
            HorizontalAlignment.Right => ContentAlignment.TopRight,
            HorizontalAlignment.Center => ContentAlignment.TopCenter,
            _ => ContentAlignment.TopLeft,
        };
    }

    /// <summary>Largest share of the row the caption may take (default 40%); a narrow card raises it so captions fit.</summary>
    [Category("Layout")]
    [DefaultValue(40)]
    public int MaxCaptionPercent
    {
        get => _maxCaptionPercent;
        set
        {
            _maxCaptionPercent = Math.Clamp(value, 10, 90);
            Arrange();
        }
    }

    /// <summary>Caption column width at 96 DPI; never more than <see cref="MaxCaptionPercent"/> of the row.</summary>
    [Category("Layout")]
    [DefaultValue(170)]
    public int CaptionWidth
    {
        get => _captionWidth;
        set
        {
            _captionWidth = Math.Max(0, value);
            Arrange();
        }
    }

    public void ApplyTheme(Theme theme)
    {
        _caption.ApplyTheme(theme);
        _value.ApplyTheme(theme);
        Arrange();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        Arrange();
    }

    private void Arrange()
    {
        if (_arranging || _caption is null || _value is null)
        {
            return;
        }

        _arranging = true;
        try
        {
            var captionWidth = Math.Min(this.ScaleDpi(_captionWidth), Width * _maxCaptionPercent / 100);
            var valueLeft = captionWidth + this.ScaleDpi(Gap);
            _value.Bounds = new Rectangle(valueLeft, 0, Math.Max(20, Width - valueLeft), _value.Height); // height follows the text
            _caption.Bounds = new Rectangle(0, 0, captionWidth, _caption.Height); // height follows the wrapped caption
            var height = Math.Max(_caption.Height, _value.Height);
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
