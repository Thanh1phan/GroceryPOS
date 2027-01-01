using System.Drawing.Drawing2D;
using System.Drawing.Printing;
using System.Drawing.Text;
using GroceryPOS.Application.Catalog.Labels;

namespace GroceryPOS.App.Printing;

/// <summary>
/// Prints a <see cref="LabelSheetPlan"/>: 40 × 30 mm labels with the product name (two lines at most), the selling
/// price and unit, and the EAN bars with their digits (or the code as text when it is not an EAN). Bars are snapped
/// to whole printer dots (2 dots a module on a 203 dpi label printer, 3 on 300 dpi) so every bar prints the same
/// width and the code scans. A4 sheets get faint cut guides; a roll prints one label per page.
/// </summary>
internal sealed class LabelPrintDocument : PrintDocument
{
    private const string FontFamilyName = "Segoe UI";
    private const float Padding = 1.5f;        // mm inside each label
    private const float TargetModule = 0.33f;  // mm, EAN nominal size
    private const int QuietModules = 7;

    private readonly LabelSheetPlan _plan;
    private Font? _name;
    private Font? _price;
    private Font? _unit;
    private Font? _digits;
    private int _page;

    public LabelPrintDocument(LabelSheetPlan plan, string documentName)
    {
        _plan = plan;
        DocumentName = documentName;
        var layout = plan.Layout;
        DefaultPageSettings.PaperSize = PaperFor(layout);
        DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);
        DefaultPageSettings.Landscape = false;
        OriginAtMargins = false;
    }

    public int PageCount => _plan.PageCount;

    protected override void OnBeginPrint(PrintEventArgs e)
    {
        base.OnBeginPrint(e);
        _page = 0;
        _name ??= new Font(FontFamilyName, 6.8f, FontStyle.Bold, GraphicsUnit.Point);
        _price ??= new Font(FontFamilyName, 11f, FontStyle.Bold, GraphicsUnit.Point);
        _unit ??= new Font(FontFamilyName, 6.5f, FontStyle.Regular, GraphicsUnit.Point);
        _digits ??= new Font(FontFamilyName, 6.5f, FontStyle.Regular, GraphicsUnit.Point);
    }

    protected override void OnPrintPage(PrintPageEventArgs e)
    {
        base.OnPrintPage(e);
        var graphics = e.Graphics!;
        graphics.PageUnit = GraphicsUnit.Millimeter;
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        // A real printer puts (0, 0) at the edge of its printable area, the preview at the paper corner.
        var preview = PrintController?.IsPreview ?? false;
        var offsetX = preview ? 0 : e.PageSettings.HardMarginX * 0.254f;
        var offsetY = preview ? 0 : e.PageSettings.HardMarginY * 0.254f;
        var dotsPerMm = Math.Max(graphics.DpiX, 96f) / 25.4f;

        foreach (var label in _plan.OnPage(_page))
        {
            DrawLabel(graphics, label.Item, (float)label.X - offsetX, (float)label.Y - offsetY, dotsPerMm);
        }

        _page++;
        e.HasMorePages = _page < _plan.PageCount;
    }

    protected override void OnEndPrint(PrintEventArgs e)
    {
        base.OnEndPrint(e);
        _page = 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _name?.Dispose();
            _price?.Dispose();
            _unit?.Dispose();
            _digits?.Dispose();
        }

        base.Dispose(disposing);
    }

    private void DrawLabel(Graphics graphics, LabelItem item, float left, float top, float dotsPerMm)
    {
        var width = (float)_plan.Layout.LabelWidthMm;
        var height = (float)_plan.Layout.LabelHeightMm;
        if (_plan.Layout.DrawCutGuides)
        {
            using var guide = new Pen(Color.Gainsboro, 0.1f) { DashStyle = DashStyle.Dot };
            graphics.DrawRectangle(guide, left, top, width, height);
        }

        var inner = width - (2 * Padding);
        using var centred = new StringFormat(StringFormatFlags.LineLimit)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisWord,
        };

        // Name: up to two lines.
        graphics.DrawString(item.Name, _name!, Brushes.Black, new RectangleF(left + Padding, top + Padding, inner, 6.4f), centred);

        // Price, with the unit in small type after it.
        var priceTop = top + Padding + 6.4f;
        var unitText = $" /{item.Unit}";
        var priceSize = graphics.MeasureString(item.PriceText, _price!);
        var unitSize = graphics.MeasureString(unitText, _unit!);
        var priceLeft = left + ((width - priceSize.Width - unitSize.Width) / 2f);
        graphics.DrawString(item.PriceText, _price!, Brushes.Black, Math.Max(left + Padding, priceLeft), priceTop);
        graphics.DrawString(unitText, _unit!, Brushes.Black, Math.Max(left + Padding, priceLeft) + priceSize.Width, priceTop + priceSize.Height - unitSize.Height - 0.4f);

        var codeTop = priceTop + 5.2f;
        var codeBottom = top + height - Padding;
        if (item.Symbol is { } symbol)
        {
            DrawBars(graphics, symbol, left, width, codeTop, codeBottom, dotsPerMm);
        }
        else
        {
            using var plain = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.Character };
            graphics.DrawString(item.CodeText, _name!, Brushes.Black, new RectangleF(left + Padding, codeTop, inner, codeBottom - codeTop), plain);
        }
    }

    private void DrawBars(Graphics graphics, EanSymbol symbol, float left, float width, float top, float bottom, float dotsPerMm)
    {
        var available = width - (2 * Padding);
        var modules = symbol.Width + (2 * QuietModules);

        // Whole printer dots per module, as close to the nominal 0.33 mm as fits.
        var dots = Math.Max(1, (int)Math.Floor(Math.Min(TargetModule, available / modules) * dotsPerMm));
        var module = dots / dotsPerMm;
        var barsWidth = symbol.Width * module;
        var x0 = left + ((width - barsWidth) / 2f);
        x0 = MathF.Round(x0 * dotsPerMm) / dotsPerMm;

        var digitsHeight = _digits!.GetHeight(graphics);
        var barsBottom = bottom - digitsHeight + 0.3f;
        var guardsBottom = barsBottom + (digitsHeight * 0.55f);

        var state = graphics.Save();
        graphics.SmoothingMode = SmoothingMode.None;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        foreach (var (start, length) in symbol.Bars())
        {
            var guard = symbol.IsGuard(start);
            graphics.FillRectangle(Brushes.Black, x0 + (start * module), top, length * module, (guard ? guardsBottom : barsBottom) - top);
        }

        graphics.Restore(state);

        // Digits under the bars, in the gaps between the guards (EAN-13: the first digit left of the start guard).
        var (lead, leftDigits, rightDigits) = symbol.Text;
        using var centred = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Near };
        var half = symbol.IsEan13 ? 42 : 28; // data modules per half
        graphics.DrawString(leftDigits, _digits, Brushes.Black, new RectangleF(x0 + (3 * module), barsBottom - 0.2f, half * module, digitsHeight), centred);
        graphics.DrawString(rightDigits, _digits, Brushes.Black, new RectangleF(x0 + ((3 + half + 5) * module), barsBottom - 0.2f, half * module, digitsHeight), centred);
        if (lead.Length > 0)
        {
            var leadWidth = graphics.MeasureString(lead, _digits).Width;
            graphics.DrawString(lead, _digits, Brushes.Black, x0 - leadWidth, barsBottom - 0.2f);
        }
    }

    public static PaperSize PaperFor(LabelLayout layout)
    {
        var widthHundredths = (int)Math.Round(layout.PageWidthMm / 25.4 * 100);
        var heightHundredths = (int)Math.Round(layout.PageHeightMm / 25.4 * 100);
        return layout.Paper == LabelPaper.A4Sheet
            ? new PaperSize("A4", widthHundredths, heightHundredths) { RawKind = (int)PaperKind.A4 }
            : new PaperSize($"Tem {layout.LabelWidthMm:0}x{layout.LabelHeightMm:0} mm", widthHundredths, heightHundredths);
    }
}
