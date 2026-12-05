using GroceryPOS.Application.Formatting;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Application.Sales;

/// <summary>One-click discount offered by the discount prompt ("10%", "Bớt lẻ: còn 52.000 ₫").</summary>
public sealed record DiscountChip(string Text, DiscountInput Discount);

/// <summary>
/// UI-free state of the POS discount prompt (F6 line / F7 invoice): mode (% or ₫), value, the live
/// "Giảm … → còn …" preview computed exactly like the cart (<see cref="Discount.AmountOn"/>), one-click chips
/// (common percentages and "bớt lẻ" – rounding the amount due down to a round figure) and a warning for large
/// discounts. Switching the mode keeps the same discount amount (10% of 52.000 ₫ becomes 5.200 ₫), so a cashier
/// who typed the number first and picked the mode afterwards does not silently give 10 ₫ instead of 10%.
/// </summary>
public sealed class DiscountDraft
{
    /// <summary>Percentages offered as chips.</summary>
    public static readonly IReadOnlyList<decimal> QuickPercents = [5m, 10m, 20m];

    /// <summary>A discount of at least this share of the base is shown as a warning.</summary>
    public const decimal LargeDiscountPercent = 50m;

    public DiscountDraft(decimal baseAmount, DiscountInput? current)
    {
        BaseAmount = Math.Max(0, baseAmount);
        if (current is { Kind: DiscountKind.Amount })
        {
            Mode = DiscountKind.Amount;
            SetValue(current.Value);
        }
        else
        {
            Mode = DiscountKind.Percent;
            SetValue(current is { Kind: DiscountKind.Percent } ? current.Value : 0);
        }

        HadDiscount = current is { IsNone: false };
    }

    /// <summary>Amount the discount applies to (line amount before discount, or the cart subtotal).</summary>
    public decimal BaseAmount { get; }

    /// <summary><see cref="DiscountKind.Percent"/> or <see cref="DiscountKind.Amount"/>.</summary>
    public DiscountKind Mode { get; private set; }

    /// <summary>Percent (0–100) or VND, depending on <see cref="Mode"/>.</summary>
    public decimal Value { get; private set; }

    /// <summary>True when the prompt opened on an existing discount ("Bỏ giảm giá" is then worth offering).</summary>
    public bool HadDiscount { get; }

    public bool IsPercent => Mode == DiscountKind.Percent;

    public int ModeIndex => IsPercent ? 0 : 1;

    public static IReadOnlyList<string> ModeNames { get; } = ["Theo %", "Theo số tiền (₫)"];

    public decimal Maximum => IsPercent ? 100m : BaseAmount;

    public int DecimalPlaces => IsPercent ? 2 : 0;

    public string Suffix => IsPercent ? "%" : "₫";

    /// <summary>"Áp dụng trên: 52.300 ₫".</summary>
    public string BaseText => $"Áp dụng trên: {Vnd.Format(BaseAmount)}";

    /// <summary>The discount to apply, or null for none.</summary>
    public DiscountInput? Result => Value <= 0
        ? null
        : IsPercent ? DiscountInput.Percent(Value) : DiscountInput.Amount(Value);

    /// <summary>Discount in đồng, exactly as the cart will compute it.</summary>
    public decimal DiscountAmount => Result?.ToDomain().AmountOn(BaseAmount) ?? 0;

    public decimal AmountAfter => BaseAmount - DiscountAmount;

    /// <summary>Share of the base the discount takes, in percent (0 when the base is 0).</summary>
    public decimal SharePercent => BaseAmount <= 0 ? 0 : Math.Round(DiscountAmount * 100m / BaseAmount, 1, MidpointRounding.AwayFromZero);

    public bool IsLarge => DiscountAmount > 0 && SharePercent >= LargeDiscountPercent;

    /// <summary>"Giảm 5.230 ₫ → còn 47.070 ₫" (plus the share when entered as an amount), or "Không giảm giá.".</summary>
    public string Preview
    {
        get
        {
            if (DiscountAmount <= 0)
            {
                return "Không giảm giá.";
            }

            var share = IsPercent ? string.Empty : $" ({SharePercent.ToString("0.#", Vnd.Culture)}%)";
            var text = $"Giảm {Vnd.Format(DiscountAmount)}{share} → còn {Vnd.Format(AmountAfter)}";
            return IsLarge ? text + $" · giảm từ {LargeDiscountPercent:0}% trở lên, vui lòng kiểm tra lại." : text;
        }
    }

    /// <summary>
    /// Chips: the common percentages, then "bớt lẻ" amounts that bring the amount due down to the next round
    /// 1.000 ₫ and 10.000 ₫ (only when they differ and leave something to pay).
    /// </summary>
    public IReadOnlyList<DiscountChip> Chips
    {
        get
        {
            var chips = new List<DiscountChip>();
            if (BaseAmount <= 0)
            {
                return chips;
            }

            chips.AddRange(QuickPercents.Select(p => new DiscountChip($"{p:0}%", DiscountInput.Percent(p))));
            var seen = new HashSet<decimal>();
            foreach (var step in new[] { 1_000m, 10_000m })
            {
                var odd = BaseAmount % step;
                if (odd > 0 && odd < BaseAmount && seen.Add(odd))
                {
                    chips.Add(new DiscountChip($"Bớt lẻ: còn {Vnd.Format(BaseAmount - odd)}", DiscountInput.Amount(odd)));
                }
            }

            return chips;
        }
    }

    /// <summary>Switches the mode, converting the value so the discount amount stays the same.</summary>
    public void SetMode(DiscountKind mode)
    {
        if (mode is not (DiscountKind.Percent or DiscountKind.Amount) || mode == Mode)
        {
            return;
        }

        var amount = DiscountAmount;
        Mode = mode;
        if (amount <= 0 || BaseAmount <= 0)
        {
            SetValue(0);
        }
        else if (IsPercent)
        {
            SetValue(amount * 100m / BaseAmount);
        }
        else
        {
            SetValue(amount);
        }
    }

    public void SetModeIndex(int index) => SetMode(index == 0 ? DiscountKind.Percent : DiscountKind.Amount);

    /// <summary>Sets the value in the current mode, rounded (2 decimals / whole đồng) and kept within 0 – <see cref="Maximum"/>.</summary>
    public void SetValue(decimal value)
    {
        var rounded = Math.Round(value, DecimalPlaces, MidpointRounding.AwayFromZero);
        Value = Math.Clamp(rounded, 0, Maximum);
    }

    public void Apply(DiscountChip chip)
    {
        ArgumentNullException.ThrowIfNull(chip);
        Mode = chip.Discount.Kind == DiscountKind.Amount ? DiscountKind.Amount : DiscountKind.Percent;
        SetValue(chip.Discount.Value);
    }

    public void Clear() => Value = 0;
}
