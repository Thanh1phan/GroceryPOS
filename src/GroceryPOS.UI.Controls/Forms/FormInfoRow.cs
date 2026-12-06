using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using GroceryPOS.UI.Controls.Drawing;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.UI.Controls.Forms;

/// <summary>
/// Read-only "caption: value" line for information dialogs (Thông tin phần mềm, summaries): a muted caption on the
/// left and the value wrapped on the right. Its height follows the wrapped value, so a long folder path takes two
/// lines instead of being cut off, and a <see cref="BaseEditDialog"/> re-lays out when it grows.
/// </summary>
public class FormInfoRow : Panel, IThemeable
{
    private const int Gap = 8;

    private readonly Label _caption;
    private readonly FormNote _value;
    private int _captionWidth = 170;
    private bool _arranging;

    public FormInfoRow()
    {
        TabStop = false;
        _caption = new Label { AutoSize = false, AutoEllipsis = true, UseMnemonic = false, Font = ThemeFonts.Get(FontRole.Body) };
        _value = new FormNote();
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

    /// <summary>Caption column width at 96 DPI; never more than 40% of the row.</summary>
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
        _caption.ForeColor = theme.Colors.TextSecondary;
        _caption.Font = ThemeFonts.Get(FontRole.Body);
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
            var captionWidth = Math.Min(this.ScaleDpi(_captionWidth), Width * 2 / 5);
            var valueLeft = captionWidth + this.ScaleDpi(Gap);
            _value.Bounds = new Rectangle(valueLeft, 0, Math.Max(20, Width - valueLeft), _value.Height); // height follows the text
            _caption.Bounds = new Rectangle(0, 0, captionWidth, _caption.Font.Height + 2);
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
