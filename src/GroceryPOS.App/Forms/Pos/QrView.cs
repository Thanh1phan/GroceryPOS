using System.ComponentModel;
using GroceryPOS.App.Printing;
using GroceryPOS.Application.Payments;

namespace GroceryPOS.App.Forms.Pos;

/// <summary>Shows a VietQR code (or <see cref="Control.Text"/> while there is none).</summary>
internal sealed class QrView : Control
{
    private string? _payload;
    private QrMatrix? _code;

    public QrView()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        TabStop = false;
        AccessibleName = "Mã VietQR";
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? Payload
    {
        get => _payload;
        set
        {
            if (_payload == value)
            {
                return;
            }

            _payload = value;
            _code = string.IsNullOrEmpty(value) ? null : QrMatrix.Encode(value);
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_code is not null)
        {
            QrPainter.Draw(e.Graphics, _code, ClientRectangle);
            return;
        }

        TextRenderer.DrawText(
            e.Graphics, Text, Font, ClientRectangle, ForeColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
    }
}
