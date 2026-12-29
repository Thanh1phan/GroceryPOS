using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Domain.Promotions;

/// <summary>
/// One cart line as the engine sees it: the product, the quantity in base units, what the line costs before any
/// discount (whole đồng) and whether the cashier gave it a manual discount (such a line never gets a promotion).
/// </summary>
public sealed record PricingLine(int ProductId, decimal BaseQuantity, decimal GrossAmount, bool HasManualDiscount = false);

/// <summary>A promotion the engine applied to the cart.</summary>
/// <param name="Discount">Total taken off by this promotion (whole đồng).</param>
/// <param name="LineIndexes">Every line the promotion uses – including the lines bought to earn a gift.</param>
/// <param name="FreeQuantity">Base units given free (mua X tặng Y), 0 otherwise.</param>
/// <param name="Sets">Whole combos sold (giá combo), 0 otherwise.</param>
public sealed record AppliedPromotion(
    int PromotionId,
    string Code,
    string Name,
    PromotionType Type,
    decimal Discount,
    IReadOnlyList<int> LineIndexes,
    decimal FreeQuantity = 0,
    int Sets = 0);

/// <summary>Result of <see cref="PromotionEngine.Apply"/>: a discount and promotion per line, in line order.</summary>
public sealed class PromotionPricing
{
    internal PromotionPricing(decimal[] lineDiscounts, int?[] linePromotionIds, IReadOnlyList<AppliedPromotion> applied)
    {
        LineDiscounts = lineDiscounts;
        LinePromotionIds = linePromotionIds;
        Applied = applied;
    }

    /// <summary>Promotion discount of each line (0 for lines without one); never more than the line's gross amount.</summary>
    public IReadOnlyList<decimal> LineDiscounts { get; }

    /// <summary>The promotion each line takes part in (null when none).</summary>
    public IReadOnlyList<int?> LinePromotionIds { get; }

    public IReadOnlyList<AppliedPromotion> Applied { get; }

    /// <summary>Equals both the sum of <see cref="LineDiscounts"/> and the sum of the applied promotions' discounts.</summary>
    public decimal TotalDiscount => LineDiscounts.Sum();
}

/// <summary>
/// Prices a cart with the promotions running at a given store-local moment.
/// <list type="bullet">
/// <item>Lines with a manual discount are left alone: promotions never stack with the cashier's line discount.</item>
/// <item>Lines of the same product (lon and thùng, or scanned twice) are counted together, in base units; a promotion
/// discount is spread over them in proportion to their amounts, in whole đồng.</item>
/// <item>Each product takes part in at most one promotion. The engine repeatedly takes the promotion that saves the
/// customer most among those whose products are still free (ties: lower promotion id first), so a product never
/// gets two promotions and the result does not depend on line order.</item>
/// <item>Giá khuyến mãi: the line costs base quantity × promotional price when that is cheaper than what it costs now
/// (a thùng already cheaper than its cans at the promotional price keeps its own price).</item>
/// <item>Mua X tặng Y (same product): of every X + Y units in the cart, Y are free. With another gift product: every X
/// units bought make Y units of the gift free, up to the gift units actually in the cart; the saving is then shared by
/// the bought units that earned the gift and the gift itself, by value (so a return refunds what was really paid). Free
/// units are valued at the average price paid per base unit of the gift's lines. Units are whole: 2,5 kg counts as 2.</item>
/// <item>Giá combo: as many whole combos as the cart holds are charged the combo price instead of their regular value;
/// the saving is spread over the combo's products by their value.</item>
/// </list>
/// </summary>
public static class PromotionEngine
{
    public static PromotionPricing Apply(IReadOnlyList<PricingLine> lines, IEnumerable<PromotionRule> rules, DateTime storeLocalNow)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(rules);

        var discounts = new decimal[lines.Count];
        var promotionIds = new int?[lines.Count];
        var groups = GroupEligible(lines);
        if (groups.Count == 0)
        {
            return new PromotionPricing(discounts, promotionIds, Array.Empty<AppliedPromotion>());
        }

        var candidates = rules
            .Where(r => r.Schedule.Covers(storeLocalNow))
            .SelectMany(r => Candidates(r, groups))
            .OrderByDescending(c => c.Discount)
            .ThenBy(c => c.Rule.PromotionId)
            .ThenBy(c => c.Products.Min())
            .ToList();

        var used = new HashSet<int>();
        var chosen = new List<Candidate>();
        foreach (var candidate in candidates)
        {
            if (candidate.Products.Any(used.Contains))
            {
                continue;
            }

            used.UnionWith(candidate.Products);
            chosen.Add(candidate);
        }

        foreach (var candidate in chosen)
        {
            foreach (var productId in candidate.Products)
            {
                var group = groups[productId];
                candidate.DiscountByProduct.TryGetValue(productId, out var productDiscount);
                var parts = Money.Allocate(productDiscount, group.Lines.Select(i => lines[i].GrossAmount).ToList());
                for (var k = 0; k < group.Lines.Count; k++)
                {
                    discounts[group.Lines[k]] += parts[k];
                    promotionIds[group.Lines[k]] = candidate.Rule.PromotionId;
                }
            }
        }

        var applied = chosen
            .GroupBy(c => c.Rule.PromotionId)
            .Select(g =>
            {
                var rule = g.First().Rule;
                var lineIndexes = g.SelectMany(c => c.Products).SelectMany(p => groups[p].Lines).Order().ToList();
                return new AppliedPromotion(
                    rule.PromotionId, rule.Code, rule.Name, rule.Type, g.Sum(c => c.Discount), lineIndexes,
                    g.Sum(c => c.FreeQuantity), g.Sum(c => c.Sets));
            })
            .OrderBy(a => a.LineIndexes[0])
            .ToList();

        return new PromotionPricing(discounts, promotionIds, applied);
    }

    private static Dictionary<int, Group> GroupEligible(IReadOnlyList<PricingLine> lines)
    {
        var groups = new Dictionary<int, Group>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.HasManualDiscount || line.BaseQuantity <= 0 || line.GrossAmount <= 0)
            {
                continue;
            }

            if (!groups.TryGetValue(line.ProductId, out var group))
            {
                group = new Group();
                groups[line.ProductId] = group;
            }

            group.Lines.Add(i);
            group.Quantity += line.BaseQuantity;
            group.Gross += line.GrossAmount;
        }

        return groups;
    }

    private static IEnumerable<Candidate> Candidates(PromotionRule rule, IReadOnlyDictionary<int, Group> groups)
    {
        switch (rule.Type)
        {
            case PromotionType.SpecialPrice:
                foreach (var item in rule.Items.Where(i => i.Role == PromotionItemRole.Discounted && i.Price is > 0))
                {
                    if (groups.TryGetValue(item.ProductId, out var group))
                    {
                        var saving = group.Gross - Money.Round(group.Quantity * item.Price!.Value);
                        if (saving > 0)
                        {
                            yield return new Candidate(rule, saving, new() { [item.ProductId] = saving }, [item.ProductId]);
                        }
                    }
                }

                break;

            case PromotionType.BuyXGetY:
                if (BuyXGetY(rule, groups) is { } gift)
                {
                    yield return gift;
                }

                break;

            case PromotionType.ComboPrice:
                if (Combo(rule, groups) is { } combo)
                {
                    yield return combo;
                }

                break;
        }
    }

    private static Candidate? BuyXGetY(PromotionRule rule, IReadOnlyDictionary<int, Group> groups)
    {
        var buy = rule.Items.FirstOrDefault(i => i.Role == PromotionItemRole.Buy);
        var gift = rule.Items.FirstOrDefault(i => i.Role == PromotionItemRole.Gift);
        if (buy is null || gift is null || buy.Quantity < 1 || gift.Quantity < 1
            || !groups.TryGetValue(buy.ProductId, out var bought) || !groups.TryGetValue(gift.ProductId, out var gifts))
        {
            return null;
        }

        decimal free;
        int[] products;
        if (buy.ProductId == gift.ProductId)
        {
            free = Math.Floor(bought.Quantity / (buy.Quantity + gift.Quantity)) * gift.Quantity;
            products = [buy.ProductId];
        }
        else
        {
            free = Math.Min(Math.Floor(bought.Quantity / buy.Quantity) * gift.Quantity, Math.Floor(gifts.Quantity));
            products = [buy.ProductId, gift.ProductId];
        }

        if (free <= 0)
        {
            return null;
        }

        var saving = Math.Min(Money.Round(free * gifts.Gross / gifts.Quantity), gifts.Gross);
        if (saving <= 0)
        {
            return null;
        }

        if (buy.ProductId == gift.ProductId)
        {
            return new Candidate(rule, saving, new() { [gift.ProductId] = saving }, products, FreeQuantity: free);
        }

        // Another product as the gift: the saving is shared by the units bought to earn it and the gift, by value, so a
        // customer who brings back only the bought goods does not get their full price back while keeping the gift free.
        var sets = Math.Ceiling(free / gift.Quantity);
        var boughtValue = Math.Min(sets * buy.Quantity, bought.Quantity) * bought.Gross / bought.Quantity;
        var split = Money.Allocate(saving, [boughtValue, saving]);
        var byProduct = new Dictionary<int, decimal>
        {
            [buy.ProductId] = Math.Min(split[0], bought.Gross),
            [gift.ProductId] = Math.Min(split[1], gifts.Gross),
        };
        return new Candidate(rule, byProduct.Values.Sum(), byProduct, products, FreeQuantity: free);
    }

    private static Candidate? Combo(PromotionRule rule, IReadOnlyDictionary<int, Group> groups)
    {
        var parts = rule.Items.Where(i => i.Role == PromotionItemRole.ComboPart && i.Quantity >= 1).ToList();
        if (parts.Count == 0 || rule.ComboPrice is not > 0 || parts.Any(p => !groups.ContainsKey(p.ProductId)))
        {
            return null;
        }

        var sets = parts.Min(p => Math.Floor(groups[p.ProductId].Quantity / p.Quantity));
        if (sets < 1)
        {
            return null;
        }

        // Regular value of the units that make up the combos, at the average price paid per base unit.
        var values = parts
            .Select(p => sets * p.Quantity * groups[p.ProductId].Gross / groups[p.ProductId].Quantity)
            .ToList();
        var saving = Money.Round(values.Sum() - sets * rule.ComboPrice.Value);
        if (saving <= 0)
        {
            return null;
        }

        var split = Money.Allocate(saving, values);
        var byProduct = new Dictionary<int, decimal>();
        for (var k = 0; k < parts.Count; k++)
        {
            byProduct[parts[k].ProductId] = Math.Min(split[k], groups[parts[k].ProductId].Gross);
        }

        return new Candidate(rule, byProduct.Values.Sum(), byProduct, parts.Select(p => p.ProductId).ToArray(), Sets: (int)sets);
    }

    private sealed class Group
    {
        public List<int> Lines { get; } = new();

        public decimal Quantity { get; set; }

        public decimal Gross { get; set; }
    }

    private sealed record Candidate(
        PromotionRule Rule,
        decimal Discount,
        Dictionary<int, decimal> DiscountByProduct,
        int[] Products,
        decimal FreeQuantity = 0,
        int Sets = 0);
}
