using GroceryPOS.Application.Formatting;

namespace GroceryPOS.Application.Catalog.Labels;

/// <summary>Paper the labels are printed on.</summary>
public enum LabelPaper
{
    /// <summary>A4 sheet (plain paper or a whole decal sheet cut by hand): 5 × 9 labels of 40 × 30 mm.</summary>
    A4Sheet = 0,

    /// <summary>Label-printer roll, one 40 × 30 mm label per page.</summary>
    Roll40x30 = 1,
}

/// <summary>Where the labels sit on a page, in millimetres from the top-left corner of the paper.</summary>
public sealed record LabelLayout(
    LabelPaper Paper,
    string Name,
    double PageWidthMm,
    double PageHeightMm,
    int Columns,
    int Rows,
    double LabelWidthMm,
    double LabelHeightMm,
    double MarginLeftMm,
    double MarginTopMm)
{
    public const double LabelWidth = 40;
    public const double LabelHeight = 30;

    public static LabelLayout A4 { get; } = new(LabelPaper.A4Sheet, "Giấy A4 (45 tem 40×30 mm)", 210, 297, 5, 9, LabelWidth, LabelHeight, 5, 13.5);

    public static LabelLayout Roll { get; } = new(LabelPaper.Roll40x30, "Cuộn tem 40×30 mm", LabelWidth, LabelHeight, 1, 1, LabelWidth, LabelHeight, 0, 0);

    public static IReadOnlyList<LabelLayout> All { get; } = [A4, Roll];

    public int PerPage => Columns * Rows;

    /// <summary>Cut guides help when a whole sheet is cut by hand; a roll is already die-cut.</summary>
    public bool DrawCutGuides => Paper == LabelPaper.A4Sheet;

    public static LabelLayout For(LabelPaper paper) => paper == LabelPaper.Roll40x30 ? Roll : A4;

    /// <summary>Top-left corner of slot <paramref name="slot"/> (0 = top-left, row by row).</summary>
    public (double X, double Y) Origin(int slot)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(slot, PerPage);
        return (MarginLeftMm + (slot % Columns * LabelWidthMm), MarginTopMm + (slot / Columns * LabelHeightMm));
    }
}

/// <summary>What is printed on one label.</summary>
/// <param name="Barcode">The code printed as bars (EAN-13 / EAN-8) or as text; null prints the product code instead.</param>
public sealed record LabelItem(int ProductId, string ProductCode, string Name, string Unit, decimal Price, string? Barcode)
{
    /// <summary>"8.000 ₫".</summary>
    public string PriceText => Vnd.Format(Price);

    /// <summary>Bars to print, or null when the code is not an EAN (or there is no code).</summary>
    public EanSymbol? Symbol => EanSymbol.TryEncode(Barcode);

    /// <summary>Text printed under the price when there are no bars: the barcode, else the product code.</summary>
    public string CodeText => Barcode ?? ProductCode;
}

/// <summary>A label placed on a page.</summary>
public sealed record PlacedLabel(LabelItem Item, int Page, int Slot, double X, double Y);

/// <summary>The whole print job: every label with its page and position.</summary>
public sealed record LabelSheetPlan(LabelLayout Layout, IReadOnlyList<PlacedLabel> Labels, int PageCount, int SkippedSlots)
{
    public IEnumerable<PlacedLabel> OnPage(int page) => Labels.Where(l => l.Page == page);
}

/// <summary>Lays labels out page by page.</summary>
public static class LabelSheetPlanner
{
    public const int MaxCopiesPerProduct = 500;
    public const int MaxLabelsPerJob = 5000;

    /// <summary>
    /// Places <paramref name="copies"/> of each item in order. On an A4 sheet printing can start at
    /// <paramref name="startSlot"/> (0-based) so a partly used decal sheet is not wasted; a roll always starts at 0.
    /// </summary>
    public static LabelSheetPlan Plan(LabelLayout layout, IEnumerable<(LabelItem Item, int Copies)> lines, int startSlot = 0)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(lines);
        var skip = layout.PerPage == 1 ? 0 : Math.Clamp(startSlot, 0, layout.PerPage - 1);

        var placed = new List<PlacedLabel>();
        var position = skip;
        foreach (var (item, copies) in lines)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (copies is < 0 or > MaxCopiesPerProduct)
            {
                throw new ArgumentOutOfRangeException(nameof(lines), copies, $"Copies must be 0 … {MaxCopiesPerProduct}.");
            }

            for (var i = 0; i < copies; i++)
            {
                if (placed.Count == MaxLabelsPerJob)
                {
                    throw new ArgumentOutOfRangeException(nameof(lines), $"At most {MaxLabelsPerJob} labels per print job.");
                }

                var slot = position % layout.PerPage;
                var (x, y) = layout.Origin(slot);
                placed.Add(new PlacedLabel(item, position / layout.PerPage, slot, x, y));
                position++;
            }
        }

        var pages = placed.Count == 0 ? 0 : placed[^1].Page + 1;
        return new LabelSheetPlan(layout, placed, pages, placed.Count == 0 ? 0 : skip);
    }
}
