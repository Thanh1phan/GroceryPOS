using GroceryPOS.App.Forms.Pos;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.UI.Controls.Display.Core;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms;

/// <summary>Maps the presenters' UI-free <see cref="Tone"/> to the label and badge styles of the views.</summary>
internal static class ToneMapping
{
    public static LabelTone ToLabelTone(this Tone tone) => tone switch
    {
        Tone.Muted => LabelTone.Muted,
        Tone.Info => LabelTone.Primary,
        Tone.Success => LabelTone.Success,
        Tone.Warning => LabelTone.Warning,
        Tone.Danger => LabelTone.Danger,
        _ => LabelTone.Normal,
    };

    public static BadgeKind ToBadgeKind(this Tone tone) => tone switch
    {
        Tone.Info => BadgeKind.Info,
        Tone.Success => BadgeKind.Success,
        Tone.Warning => BadgeKind.Warning,
        Tone.Danger => BadgeKind.Danger,
        _ => BadgeKind.Neutral,
    };

    public static NoteTone ToNoteTone(this Tone tone) => tone switch
    {
        Tone.Muted => NoteTone.Muted,
        Tone.Info => NoteTone.Primary,
        Tone.Success => NoteTone.Success,
        Tone.Warning => NoteTone.Warning,
        Tone.Danger => NoteTone.Danger,
        _ => NoteTone.Normal,
    };

    /// <summary>Text color of a plain label for <paramref name="tone"/>; <paramref name="normal"/> when the tone is Normal.</summary>
    public static Color ToColor(this Tone tone, ColorTokens colors, Color? normal = null) => tone switch
    {
        Tone.Muted => colors.TextSecondary,
        Tone.Info => colors.Primary,
        Tone.Success => colors.Success,
        Tone.Warning => colors.Warning,
        Tone.Danger => colors.Danger,
        _ => normal ?? colors.TextPrimary,
    };
}
