using GroceryPOS.Application.Formatting;

namespace GroceryPOS.Application.Catalog;

/// <summary>What looks wrong with a pack price after the price of the base unit changed.</summary>
public enum PackPriceIssue
{
    /// <summary>The pack still looks sensibly priced.</summary>
    None,

    /// <summary>The pack now costs more than buying its pieces one by one: customers are better off buying singles.</summary>
    DearerThanSingles,

    /// <summary>The pack now sells at or below the cost of its pieces.</summary>
    AtOrBelowCost,

    /// <summary>
    /// The base price went up but the pack did not follow: the pack is now much cheaper per piece than before
    /// (the gap to singles grew by at least <see cref="PackPriceReview.WidenedGapPoints"/> percentage points).
    /// </summary>
    GapWidened,
}

/// <summary>One pack (lốc, thùng…) judged against the new base price.</summary>
/// <param name="SavingPercent">How much cheaper than singles per piece now (negative when dearer).</param>
/// <param name="OldSavingPercent">The same before the base price changed; null when there was no base price.</param>
public sealed record PackPriceCheck(
    ProductUnitInput Unit,
    decimal PerBaseUnit,
    decimal SinglesPrice,
    decimal SavingPercent,
    decimal? OldSavingPercent,
    PackPriceIssue Issue,
    string Text);

/// <summary>
/// After the selling price of the base unit changes (on the product dialog or by Excel import), the prices of its
/// packs stay as they were. This checks each pack against the new base price and cost so the user is reminded to
/// review them: a pack dearer than its pieces, a pack at or below cost, or a pack whose discount suddenly grew a lot.
/// </summary>
public sealed record PackPriceReview(
    string ProductCode,
    string ProductName,
    string BaseUnit,
    decimal OldSellPrice,
    decimal NewSellPrice,
    IReadOnlyList<PackPriceCheck> Packs)
{
    /// <summary>A pack whose saving vs singles grew by this many percentage points (or more) is flagged (10).</summary>
    public const decimal WidenedGapPoints = 10m;

    /// <summary>True when at least one pack should be looked at.</summary>
    public bool NeedsAttention => Packs.Any(p => p.Issue != PackPriceIssue.None);

    /// <summary>The worst issue: below cost first, then dearer than singles, then a widened gap.</summary>
    public PackPriceIssue WorstIssue =>
        Packs.Any(p => p.Issue == PackPriceIssue.AtOrBelowCost) ? PackPriceIssue.AtOrBelowCost
        : Packs.Any(p => p.Issue == PackPriceIssue.DearerThanSingles) ? PackPriceIssue.DearerThanSingles
        : Packs.Any(p => p.Issue == PackPriceIssue.GapWidened) ? PackPriceIssue.GapWidened
        : PackPriceIssue.None;

    /// <summary>"Giá bán lẻ 15.000 ₫ → 16.000 ₫ / lon."</summary>
    public string Headline =>
        $"Giá bán lẻ {Vnd.Format(OldSellPrice)} → {Vnd.Format(NewSellPrice)} / {BaseUnit}. Giá đơn vị quy đổi vẫn giữ như cũ:";

    /// <summary>Headline plus one line per pack, the flagged ones first.</summary>
    public string Text => Headline + "\n" + string.Join(
        "\n", Packs.OrderBy(p => p.Issue == PackPriceIssue.None ? 1 : 0).ThenBy(p => p.Unit.Factor).Select(p => "• " + p.Text));

    /// <summary>One line for a list (Excel import notes): only the flagged packs.</summary>
    public string ShortText
    {
        get
        {
            var flagged = Packs.Where(p => p.Issue != PackPriceIssue.None).Select(p => $"{p.Unit.Name} ({IssueWord(p.Issue)})").ToList();
            var start = $"Giá lẻ {Vnd.Format(OldSellPrice)} → {Vnd.Format(NewSellPrice)}";
            return flagged.Count == 0
                ? $"{start}; giá {string.Join(", ", Packs.Select(p => p.Unit.Name))} giữ nguyên, vẫn hợp lý."
                : $"{start}: xem lại giá {string.Join(", ", flagged)} ở Đơn vị quy đổi.";
        }
    }

    /// <summary>
    /// The review for a product whose base selling price went from <paramref name="oldSellPrice"/> to
    /// <paramref name="newSellPrice"/>; null when the price did not change or there are no packs.
    /// </summary>
    public static PackPriceReview? For(
        string productCode,
        string productName,
        string baseUnit,
        decimal oldSellPrice,
        decimal newSellPrice,
        decimal costPrice,
        IReadOnlyList<ProductUnitInput> units)
    {
        ArgumentNullException.ThrowIfNull(units);
        if (oldSellPrice == newSellPrice || newSellPrice <= 0)
        {
            return null;
        }

        var packs = units.Where(u => u.Factor >= 2 && u.SellPrice > 0).OrderBy(u => u.Factor).ToList();
        if (packs.Count == 0)
        {
            return null;
        }

        return new PackPriceReview(
            productCode,
            productName,
            baseUnit,
            oldSellPrice,
            newSellPrice,
            packs.Select(u => Check(u, baseUnit, oldSellPrice, newSellPrice, costPrice)).ToList());
    }

    /// <summary>The review for a product as read by <see cref="IProductUnitService"/> after its price changed.</summary>
    public static PackPriceReview? For(ProductUnitsDto product, decimal oldSellPrice)
    {
        ArgumentNullException.ThrowIfNull(product);
        return For(product.Code, product.Name, product.BaseUnit, oldSellPrice, product.SellPrice, product.CostPrice, product.Units);
    }

    public static string IssueWord(PackPriceIssue issue) => issue switch
    {
        PackPriceIssue.AtOrBelowCost => "không có lãi",
        PackPriceIssue.DearerThanSingles => "đắt hơn mua lẻ",
        PackPriceIssue.GapWidened => "rẻ hơn lẻ quá nhiều",
        _ => "hợp lý",
    };

    private static PackPriceCheck Check(ProductUnitInput unit, string baseUnit, decimal oldSell, decimal newSell, decimal cost)
    {
        var singles = newSell * unit.Factor;
        var saving = Percent(singles - unit.SellPrice, singles);
        decimal? oldSaving = oldSell > 0 ? Percent((oldSell * unit.Factor) - unit.SellPrice, oldSell * unit.Factor) : null;
        var perBase = Vnd.Round(unit.SellPrice / unit.Factor);

        var issue = cost > 0 && unit.SellPrice <= cost * unit.Factor ? PackPriceIssue.AtOrBelowCost
            : unit.SellPrice > singles ? PackPriceIssue.DearerThanSingles
            : oldSaving is { } before && newSell > oldSell && saving - before >= WidenedGapPoints ? PackPriceIssue.GapWidened
            : PackPriceIssue.None;

        var compare = saving == 0
            ? "bằng giá mua lẻ"
            : saving > 0 ? $"rẻ hơn lẻ {P(saving)}" : $"đắt hơn lẻ {P(-saving)}";
        if (oldSaving is { } was && was != saving)
        {
            compare += was == 0 ? " (trước: bằng giá lẻ)" : was > 0 ? $" (trước: rẻ hơn {P(was)})" : $" (trước: đắt hơn {P(-was)})";
        }

        var text = $"1 {unit.Name} ({unit.Factor.ToString("#,0", Vnd.Culture)} {baseUnit}) {Vnd.Format(unit.SellPrice)} = {Vnd.Format(perBase)}/{baseUnit}, {compare}";
        text += issue switch
        {
            PackPriceIssue.AtOrBelowCost => $" – không có lãi (giá vốn {Vnd.Format(cost * unit.Factor)}).",
            PackPriceIssue.DearerThanSingles => $" – mua lẻ {unit.Factor.ToString("#,0", Vnd.Culture)} {baseUnit} chỉ {Vnd.Format(singles)}.",
            PackPriceIssue.GapWidened => $" – gợi ý giữ mức giảm cũ: {Vnd.Format(Suggest(unit, oldSaving ?? 0, newSell))}.",
            _ => ".",
        };

        return new PackPriceCheck(unit, perBase, singles, saving, oldSaving, issue, text);
    }

    /// <summary>The pack price that keeps the old saving against the new base price, rounded to 1.000 ₫.</summary>
    public static decimal Suggest(ProductUnitInput unit, decimal oldSavingPercent, decimal newSellPrice)
    {
        ArgumentNullException.ThrowIfNull(unit);
        var raw = newSellPrice * unit.Factor * (1 - (oldSavingPercent / 100m));
        return Math.Round(raw / 1_000m, 0, MidpointRounding.AwayFromZero) * 1_000m;
    }

    private static decimal Percent(decimal part, decimal whole) =>
        whole <= 0 ? 0 : Math.Round(part / whole * 100m, 1, MidpointRounding.AwayFromZero);

    private static string P(decimal percent) => percent.ToString("0.#", Vnd.Culture) + "%";
}
