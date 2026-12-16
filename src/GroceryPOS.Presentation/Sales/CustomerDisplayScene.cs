using GroceryPOS.Application.Payments;
using GroceryPOS.Application.Sales;

namespace GroceryPOS.Presentation.Sales;

/// <summary>A rectangle of the customer screen, in device-independent pixels (96 dpi).</summary>
public readonly record struct SceneRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;

    public int Bottom => Y + Height;
}

/// <summary>Background colours of the customer screen; the view maps them to theme tokens.</summary>
public enum ScenePaint
{
    /// <summary>The coloured band with the store name (theme primary).</summary>
    Header,

    /// <summary>The amount-to-pay area (theme surface).</summary>
    Panel,

    /// <summary>Every other list row (theme alternate surface).</summary>
    Stripe,

    /// <summary>The newest line of the cart.</summary>
    Highlight,
}

/// <summary>Text colours of the customer screen; the view maps them to theme tokens.</summary>
public enum SceneInk
{
    Text,
    Muted,
    Accent,
    OnHeader,
    Success,
}

public enum SceneAlign
{
    Left,
    Center,
    Right,
}

/// <summary>A QR code, drawn black on white in both themes.</summary>
public sealed record SceneQr(QrMatrix Code, SceneRect Bounds);

public sealed record SceneFill(ScenePaint Paint, SceneRect Bounds);

/// <summary>
/// One text of the customer screen. Sizes are in points. When <see cref="MinFontSize"/> is smaller than
/// <see cref="FontSize"/> the view shrinks the text until it fits the width (the amount, the product just scanned)
/// before cutting it with "…"; otherwise it is cut at <see cref="FontSize"/>.
/// </summary>
public sealed record SceneText(
    string Text,
    SceneRect Bounds,
    float FontSize,
    float MinFontSize,
    bool Bold,
    SceneInk Ink,
    SceneAlign Align);

public enum CustomerDisplayArrangement
{
    /// <summary>No sale: store name and a big greeting, nothing else.</summary>
    Welcome,

    /// <summary>Lines on top, amount panel along the bottom (portrait, 4:3 or small windows).</summary>
    Stacked,

    /// <summary>Lines on the left, amount panel on the right (wide screens such as a 16:9 TV).</summary>
    SideBySide,

    /// <summary>Paying by transfer: the VietQR code as large as it fits, with amount and account beside or below it.</summary>
    Transfer,
}

/// <summary>
/// Màn hình khách laid out for a given window size: every rectangle, font size and colour role, so the view only
/// paints. Text grows with the window (a 1080p TV gets large type, an 800×480 customer screen stays readable) and
/// shrinks step by step on small windows; the list shows as many of the newest lines as fit, with
/// "… và n mặt hàng trước" when older ones are left out, and the line just scanned is dropped from the top before
/// the list gets shorter than two rows. Nothing overlaps and the amount to pay is always shown.
/// </summary>
public sealed record CustomerDisplayScene(
    CustomerDisplayArrangement Arrangement,
    float Unit,
    IReadOnlyList<SceneFill> Fills,
    IReadOnlyList<SceneText> Texts,
    int VisibleLines,
    int HiddenLines,
    bool ShowsLastItem)
{
    public SceneQr? Qr { get; init; }

    /// <summary>Smallest list text, in pixels: below this the screen cannot be read from the other side of the counter.</summary>
    public const float MinUnit = 12f;

    /// <summary>Largest list text, in pixels.</summary>
    public const float MaxUnit = 48f;

    /// <summary>Lists narrower than this drop the "SL × giá" column (the line just scanned still shows it).</summary>
    public const int DetailColumnMinWidth = 520;

    /// <summary>
    /// Stacked panels at least this wide put items / savings / member on the left of the amount instead of above
    /// it, so the list keeps more rows.
    /// </summary>
    public const int SplitPanelMinWidth = 560;

    public static CustomerDisplayScene Compose(CustomerDisplayState state, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(state);
        width = Math.Max(1, width);
        height = Math.Max(1, height);

        var unit = Math.Clamp(Math.Min(height / 22f, width / 34f), MinUnit, MaxUnit);
        if (state.Mode == CustomerDisplayMode.Welcome)
        {
            return ComposeWelcome(state, width, height, unit);
        }

        if (state is { Mode: CustomerDisplayMode.Shopping, Transfer: { } transfer })
        {
            return ComposeTransfer(state, transfer, width, height, unit);
        }

        var sideBySide = width >= 900 && width >= height * 1.45f;
        var wanted = Math.Min(2, state.Lines.Count);
        while (true)
        {
            var scene = sideBySide
                ? ComposeSideBySide(state, width, height, unit)
                : ComposeStacked(state, width, height, unit);
            if (scene is not null && scene.VisibleLines >= wanted)
            {
                return scene;
            }

            if (unit <= MinUnit)
            {
                // Too small for even the smallest type: keep the amount and as many lines as fit.
                return scene ?? ComposeStacked(state, width, height, unit, force: true)!;
            }

            unit = Math.Max(MinUnit, unit * 0.9f);
        }
    }

    private static CustomerDisplayScene ComposeWelcome(CustomerDisplayState state, int width, int height, float unit)
    {
        var builder = new Builder();
        var headerHeight = builder.Header(state.Headline, width, unit);
        var greetingPx = unit * 2.4f;
        var greetingHeight = Px(greetingPx * 1.4f);
        var pad = Px(unit * 1.2f);
        var top = headerHeight + Math.Max(0, (height - headerHeight - greetingHeight) / 2);
        builder.Text(
            state.AmountCaption,
            new SceneRect(pad, top, Math.Max(1, width - (2 * pad)), greetingHeight),
            greetingPx,
            greetingPx * 0.5f,
            bold: true,
            SceneInk.Accent,
            SceneAlign.Center);
        return builder.Build(CustomerDisplayArrangement.Welcome, unit, 0, 0, showsLastItem: false);
    }

    /// <summary>The lines give way: at this point the customer only needs the code and something to check it against.</summary>
    private static CustomerDisplayScene ComposeTransfer(CustomerDisplayState state, TransferQr transfer, int width, int height, float unit)
    {
        while (true)
        {
            var builder = new Builder();
            var pad = Px(unit * 1.2f);
            var top = builder.Header(state.Headline, width, unit) + (pad / 2);
            var area = new SceneRect(pad, top, Math.Max(1, width - (2 * pad)), Math.Max(1, height - top - (pad / 2)));
            var beside = area.Width >= area.Height * 1.2f;

            var rows = new List<(string Text, float Px, bool Bold, SceneInk Ink)>
            {
                ("Quét mã để chuyển khoản", unit * 1.1f, false, SceneInk.Muted),
                (transfer.AmountText, unit * 2.6f, true, SceneInk.Accent),
                (transfer.BankName, unit, false, SceneInk.Text),
                (transfer.AccountNumber, unit * 1.2f, true, SceneInk.Text),
                (transfer.AccountName, unit, false, SceneInk.Text),
                ($"Nội dung: {transfer.Content}", unit * 0.95f, false, SceneInk.Muted),
            };
            if (!string.IsNullOrEmpty(state.FooterText))
            {
                rows.Add((state.FooterText, unit * 0.95f, false, SceneInk.Muted)); // trả trước … · ghi nợ …
            }

            rows.RemoveAll(r => r.Text.Length == 0);
            var textHeight = rows.Sum(r => Px(r.Px * 1.45f));
            var qr = beside
                ? Math.Min(area.Height, Px(area.Width * 0.5f))
                : Math.Min(area.Width, area.Height - textHeight - (pad / 2));
            if (unit > MinUnit && (textHeight > area.Height || (!beside && qr < Math.Min(area.Width * 0.6f, area.Height * 0.5f))))
            {
                unit = Math.Max(MinUnit, unit * 0.9f);
                continue;
            }

            qr = Math.Max(1, qr);
            SceneRect code;
            SceneRect texts;
            if (beside)
            {
                code = new SceneRect(area.X, area.Y + ((area.Height - qr) / 2), qr, qr);
                var left = code.Right + pad;
                texts = new SceneRect(left, area.Y + Math.Max(0, (area.Height - textHeight) / 2), Math.Max(1, area.Right - left), textHeight);
            }
            else
            {
                var y = area.Y + Math.Max(0, (area.Height - qr - (pad / 2) - textHeight) / 2);
                code = new SceneRect(area.X + ((area.Width - qr) / 2), y, qr, qr);
                texts = new SceneRect(area.X, code.Bottom + (pad / 2), area.Width, textHeight);
            }

            var rowTop = texts.Y;
            foreach (var row in rows)
            {
                var rowHeight = Px(row.Px * 1.45f);
                builder.Text(row.Text, new SceneRect(texts.X, rowTop, texts.Width, rowHeight), row.Px, row.Px * 0.5f, row.Bold, row.Ink,
                    beside ? SceneAlign.Left : SceneAlign.Center);
                rowTop += rowHeight;
            }

            var lines = state.Lines.Count + state.EarlierLines;
            return builder.Build(CustomerDisplayArrangement.Transfer, unit, 0, lines, showsLastItem: false) with
            {
                Qr = new SceneQr(QrMatrix.Encode(transfer.Payload), code),
            };
        }
    }

    private static CustomerDisplayScene? ComposeStacked(CustomerDisplayState state, int width, int height, float unit, bool force = false)
    {
        var builder = new Builder();
        var pad = Px(unit * 1.2f);
        var headerHeight = builder.Header(state.Headline, width, unit);

        var contentWidth = Math.Max(1, width - (2 * pad));
        var block = AmountBlock.Measure(state, unit, pad, split: contentWidth >= SplitPanelMinWidth);
        var panelTop = Math.Max(headerHeight, height - block.Height);
        if (panelTop == headerHeight && !force && height - headerHeight < block.Height)
        {
            return null;
        }

        builder.Fill(ScenePaint.Panel, new SceneRect(0, panelTop, width, height - panelTop));
        block.Place(builder, new SceneRect(pad, panelTop, contentWidth, height - panelTop), SceneAlign.Right, Px(unit * 1.2f));

        var body = new SceneRect(pad, headerHeight + (pad / 2), Math.Max(1, width - (2 * pad)), Math.Max(0, panelTop - headerHeight - pad));
        return ComposeBody(builder, state, body, unit, CustomerDisplayArrangement.Stacked);
    }

    private static CustomerDisplayScene? ComposeSideBySide(CustomerDisplayState state, int width, int height, float unit)
    {
        var builder = new Builder();
        var pad = Px(unit * 1.2f);
        var headerHeight = builder.Header(state.Headline, width, unit);

        var listWidth = Px(width * 0.58f);
        var panel = new SceneRect(listWidth, headerHeight, width - listWidth, Math.Max(0, height - headerHeight));
        var block = AmountBlock.Measure(state, unit, pad, split: false);
        if (block.Height > panel.Height)
        {
            return null;
        }

        builder.Fill(ScenePaint.Panel, panel);
        var blockTop = panel.Y + ((panel.Height - block.Height) / 2);
        block.Place(
            builder,
            new SceneRect(panel.X + pad, blockTop, Math.Max(1, panel.Width - (2 * pad)), block.Height),
            SceneAlign.Center,
            pad);

        var body = new SceneRect(pad, headerHeight + (pad / 2), Math.Max(1, listWidth - (2 * pad)), Math.Max(0, height - headerHeight - pad));
        return ComposeBody(builder, state, body, unit, CustomerDisplayArrangement.SideBySide);
    }

    /// <summary>The line just scanned (when there is room) and the list of lines.</summary>
    private static CustomerDisplayScene ComposeBody(
        Builder builder,
        CustomerDisplayState state,
        SceneRect body,
        float unit,
        CustomerDisplayArrangement arrangement)
    {
        var rowHeight = Px(unit * 2f);
        var heroPx = unit * 1.6f;
        var heroHeight = Px(heroPx * 1.45f);
        var detailPx = unit * 1.05f;
        var detailHeight = Px(unit * 1.6f);

        var y = body.Y;
        var showsLastItem = false;
        if (state.Mode == CustomerDisplayMode.Shopping && !string.IsNullOrEmpty(state.LastItemName))
        {
            var withDetail = !string.IsNullOrEmpty(state.LastItemDetail) && body.Height >= heroHeight + detailHeight + (3 * rowHeight);
            if (withDetail || body.Height >= heroHeight + (3 * rowHeight))
            {
                showsLastItem = true;
                builder.Text(state.LastItemName!, new SceneRect(body.X, y, body.Width, heroHeight), heroPx, heroPx * 0.7f, bold: true, SceneInk.Text, SceneAlign.Left);
                y += heroHeight;
                if (withDetail)
                {
                    builder.Text(state.LastItemDetail!, new SceneRect(body.X, y, body.Width, detailHeight), detailPx, detailPx, bold: false, SceneInk.Muted, SceneAlign.Left);
                    y += detailHeight;
                }

                y += Px(unit * 0.5f);
            }
        }

        var capacity = Math.Max(0, (body.Bottom - y) / rowHeight);
        var (visible, hidden) = ComposeRows(builder, state, new SceneRect(body.X, y, body.Width, capacity * rowHeight), rowHeight, capacity, unit);
        return builder.Build(arrangement, unit, visible, hidden, showsLastItem);
    }

    private static (int Visible, int Hidden) ComposeRows(Builder builder, CustomerDisplayState state, SceneRect area, int rowHeight, int capacity, float unit)
    {
        var lines = state.Lines;
        if (capacity <= 0 || lines.Count == 0)
        {
            return (0, lines.Count + state.EarlierLines);
        }

        var shownCount = Math.Min(lines.Count, capacity);
        var hidden = state.EarlierLines + (lines.Count - shownCount);
        if (hidden > 0 && shownCount == capacity && capacity >= 2)
        {
            shownCount--; // make room for "… và n mặt hàng trước"
            hidden++;
        }

        var showNote = hidden > 0 && shownCount < capacity;
        var shown = lines.Skip(lines.Count - shownCount).ToList();
        var gap = Px(unit * 0.8f);
        var inner = new SceneRect(area.X + (gap / 2), area.Y, Math.Max(1, area.Width - gap), rowHeight);
        var amountWidth = Px(inner.Width * 0.25f);
        var detailWidth = area.Width >= DetailColumnMinWidth ? Px(inner.Width * 0.23f) : 0;
        var nameWidth = Math.Max(1, inner.Width - amountWidth - detailWidth - (detailWidth > 0 ? 2 * gap : gap));
        var shopping = state.Mode == CustomerDisplayMode.Shopping;

        var row = 0;
        if (showNote)
        {
            builder.Text(
                $"… và {hidden:#,0} mặt hàng trước",
                new SceneRect(inner.X, area.Y, inner.Width, rowHeight),
                unit * 0.9f,
                unit * 0.9f,
                bold: false,
                SceneInk.Muted,
                SceneAlign.Left);
            row++;
        }

        for (var i = 0; i < shown.Count; i++, row++)
        {
            var line = shown[i];
            var top = area.Y + (row * rowHeight);
            var newest = shopping && i == shown.Count - 1;
            if (newest)
            {
                builder.Fill(ScenePaint.Highlight, new SceneRect(area.X, top, area.Width, rowHeight));
            }
            else if (row % 2 == 1)
            {
                builder.Fill(ScenePaint.Stripe, new SceneRect(area.X, top, area.Width, rowHeight));
            }

            builder.Text(line.Name, new SceneRect(inner.X, top, nameWidth, rowHeight), unit, unit, bold: newest, SceneInk.Text, SceneAlign.Left);
            if (detailWidth > 0 && line.Detail.Length > 0)
            {
                builder.Text(line.Detail, new SceneRect(inner.X + nameWidth + gap, top, detailWidth, rowHeight), unit * 0.9f, unit * 0.9f, bold: false, SceneInk.Muted, SceneAlign.Left);
            }

            builder.Text(line.Amount, new SceneRect(inner.Right - amountWidth, top, amountWidth, rowHeight), unit, unit * 0.75f, bold: true, SceneInk.Text, SceneAlign.Right);
        }

        return (shown.Count, hidden);
    }

    private static int Px(float value) => (int)MathF.Round(value);

    /// <summary>Pixels (96 dpi) → points, rounded to half a point so the view's font cache stays small.</summary>
    internal static float Points(float pixels) => MathF.Round(pixels * 0.75f * 2f) / 2f;

    /// <summary>
    /// Items, savings, member (the info rows), caption, amount and payment footer – sized once, placed by the
    /// arrangement. Split: info rows in a left column, the rest right-aligned beside them.
    /// </summary>
    private sealed class AmountBlock
    {
        private readonly List<Row> _info = new();
        private readonly List<Row> _main = new();
        private bool _split;
        private int _pad;

        public int Height { get; private set; }

        public static AmountBlock Measure(CustomerDisplayState state, float unit, int pad, bool split)
        {
            var block = new AmountBlock { _split = split, _pad = pad };
            var infoPx = unit * 0.95f;
            var infoHeight = Px(unit * 1.55f);
            if (!string.IsNullOrEmpty(state.ItemsText))
            {
                block._info.Add(new Row(state.ItemsText, infoPx, infoHeight, false, SceneInk.Muted, infoPx));
            }

            if (!string.IsNullOrEmpty(state.DiscountText))
            {
                block._info.Add(new Row(state.DiscountText, infoPx, infoHeight, true, SceneInk.Success, infoPx * 0.85f));
            }

            if (!string.IsNullOrEmpty(state.MemberText))
            {
                block._info.Add(new Row(state.MemberText, infoPx, infoHeight, false, SceneInk.Muted, infoPx * 0.85f));
            }

            var captionPx = unit * 1.1f;
            block._main.Add(new Row(state.AmountCaption, captionPx, Px(unit * 1.7f), false, SceneInk.Muted, captionPx));

            var amountPx = unit * 3.4f;
            var amountInk = state.Mode == CustomerDisplayMode.ThankYou ? SceneInk.Success : SceneInk.Accent;
            block._main.Add(new Row(state.AmountText, amountPx, Px(amountPx * 1.3f), true, amountInk, amountPx * 0.45f));

            // After payment the list already shows tổng tiền / khách đưa / tiền thừa: the footer would repeat it.
            var summaryListed = state.Mode == CustomerDisplayMode.ThankYou && state.Lines.Count > 0;
            if (!string.IsNullOrEmpty(state.FooterText) && !summaryListed)
            {
                block._main.Add(new Row(state.FooterText, unit, Px(unit * 1.6f), false, SceneInk.Muted, unit * 0.8f));
            }

            var info = block._info.Sum(r => r.Height);
            var main = block._main.Sum(r => r.Height);
            block.Height = (split ? Math.Max(info, main) : info + main) + pad;
            return block;
        }

        public void Place(Builder builder, SceneRect area, SceneAlign align, int gap)
        {
            var top = area.Y + (_pad / 2);
            if (!_split || _info.Count == 0)
            {
                Stack(builder, _info.Concat(_main), area.X, top, area.Width, align);
                return;
            }

            var infoWidth = Px((area.Width - gap) * 0.4f);
            var info = _info.Sum(r => r.Height);
            var main = _main.Sum(r => r.Height);
            Stack(builder, _info, area.X, top + Math.Max(0, (main - info) / 2), infoWidth, SceneAlign.Left);
            Stack(builder, _main, area.X + infoWidth + gap, top + Math.Max(0, (info - main) / 2), area.Width - infoWidth - gap, align);
        }

        private static void Stack(Builder builder, IEnumerable<Row> rows, int x, int y, int width, SceneAlign align)
        {
            foreach (var row in rows)
            {
                builder.Text(row.Text, new SceneRect(x, y, Math.Max(1, width), row.Height), row.Px, row.MinPx, row.Bold, row.Ink, align);
                y += row.Height;
            }
        }

        private sealed record Row(string Text, float Px, int Height, bool Bold, SceneInk Ink, float MinPx);
    }

    private sealed class Builder
    {
        private readonly List<SceneFill> _fills = new();
        private readonly List<SceneText> _texts = new();

        /// <returns>Height of the band.</returns>
        public int Header(string headline, int width, float unit)
        {
            var px = unit * 1.15f;
            var height = Px(px * 2.1f);
            var pad = Px(unit * 1.2f);
            Fill(ScenePaint.Header, new SceneRect(0, 0, width, height));
            Text(headline, new SceneRect(pad, 0, Math.Max(1, width - (2 * pad)), height), px, px * 0.75f, bold: true, SceneInk.OnHeader, SceneAlign.Center);
            return height;
        }

        public void Fill(ScenePaint paint, SceneRect bounds)
        {
            if (bounds.Width > 0 && bounds.Height > 0)
            {
                _fills.Add(new SceneFill(paint, bounds));
            }
        }

        public void Text(string text, SceneRect bounds, float px, float minPx, bool bold, SceneInk ink, SceneAlign align)
        {
            if (!string.IsNullOrEmpty(text) && bounds.Width > 0 && bounds.Height > 0)
            {
                _texts.Add(new SceneText(text, bounds, Points(px), Math.Min(Points(px), Points(minPx)), bold, ink, align));
            }
        }

        public CustomerDisplayScene Build(CustomerDisplayArrangement arrangement, float unit, int visible, int hidden, bool showsLastItem) =>
            new(arrangement, unit, _fills, _texts, visible, hidden, showsLastItem);
    }
}
