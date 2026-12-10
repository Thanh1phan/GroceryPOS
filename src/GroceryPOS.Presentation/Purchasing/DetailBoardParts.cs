using GroceryPOS.Application.Catalog;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Presentation.Mvp;

namespace GroceryPOS.Presentation.Purchasing;

/// <summary>A "caption: value" line of a read-only slip window (Lập lúc, HĐ NCC, Lý do hủy).</summary>
public sealed record SlipFact(string Caption, string Value, Tone Tone = Tone.Normal);

/// <summary>A KPI card of a read-only slip window: caption, value, note under it and accent.</summary>
public sealed record SlipStat(string Caption, string Value, string Note, Tone Tone);

/// <summary>Formatting shared by the read-only purchasing slips (phiếu nhập, phiếu trả hàng NCC).</summary>
internal static class SlipFormat
{
    public static string Time(DateTimeOffset value, TimeSpan offset) =>
        value.ToOffset(offset).ToString("HH:mm dd/MM/yyyy", Vnd.Culture);

    public static string Quantity(decimal value) => value.ToString("#,0.###", Vnd.Culture);

    public static string Count(int value) => value.ToString("#,0", Vnd.Culture);

    /// <summary>"+12.000 ₫" / "−3.000 ₫" / "0 ₫".</summary>
    public static string Signed(decimal amount) => amount switch
    {
        > 0 => "+" + Vnd.Format(amount),
        < 0 => "−" + Vnd.Format(-amount),
        _ => Vnd.Format(0),
    };

    public static Tone ToneOf(PriceMarginTone tone) => tone switch
    {
        PriceMarginTone.Loss => Tone.Danger,
        PriceMarginTone.Thin => Tone.Warning,
        _ => Tone.Normal,
    };
}
