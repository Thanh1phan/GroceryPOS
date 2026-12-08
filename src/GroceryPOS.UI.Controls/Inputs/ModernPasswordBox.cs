using System.ComponentModel;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.UI.Controls.Inputs;

/// <summary>
/// Password box: masked <see cref="ModernTextBox"/> with a lock icon, an eye at the right end that shows / hides what was
/// typed, and a "Caps Lock đang bật" warning under the box while it has focus with Caps Lock on (the most common reason a
/// correct password is refused at the counter). The warning never replaces an error set by the form.
/// </summary>
[ToolboxItem(true)]
public class ModernPasswordBox : ModernTextBox
{
    private bool _revealed;
    private bool _capsWarningShown;

    public ModernPasswordBox()
    {
        UseSystemPasswordChar = true;
        IconGlyph = Glyphs.Lock;
        TrailingGlyph = Glyphs.View;
        TrailingIconClick += (_, _) =>
        {
            Revealed = !Revealed;
            InnerTextBox.Focus();
            InnerTextBox.SelectionStart = InnerTextBox.TextLength;
        };
        InnerTextBox.KeyUp += (_, _) => UpdateCapsLockWarning();
        InnerTextBox.GotFocus += (_, _) => UpdateCapsLockWarning();
        InnerTextBox.LostFocus += (_, _) => UpdateCapsLockWarning();
    }

    /// <summary>True while the password is shown in clear text (eye pressed).</summary>
    [Category("Behavior")]
    [DefaultValue(false)]
    public bool Revealed
    {
        get => _revealed;
        set
        {
            if (_revealed == value)
            {
                return;
            }

            _revealed = value;
            UseSystemPasswordChar = !value;
            TrailingGlyph = value ? Glyphs.Hide : Glyphs.View;
        }
    }

    /// <summary>Text of the Caps Lock warning; null turns the warning off.</summary>
    [Category("Behavior")]
    [DefaultValue("Caps Lock đang bật")]
    public string? CapsLockWarning { get; set; } = "Caps Lock đang bật";

    /// <summary>Masks the password again and clears the text (after a failed attempt).</summary>
    public void Reset()
    {
        Revealed = false;
        Clear();
    }

    private void UpdateCapsLockWarning()
    {
        var on = CapsLockWarning is not null && InnerTextBox.Focused && IsKeyLocked(Keys.CapsLock);
        if (on && !_capsWarningShown && ValidationState == ValidationState.None)
        {
            _capsWarningShown = true;
            SetWarning(CapsLockWarning!);
        }
        else if (!on && _capsWarningShown)
        {
            _capsWarningShown = false;
            if (ValidationState == ValidationState.Warning && ValidationMessage == CapsLockWarning)
            {
                ClearValidation();
            }
        }
    }
}
