using GroceryPOS.Application.Sales;
using GroceryPOS.UI.Controls.Buttons;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Inputs;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms.Pos;

/// <summary>
/// Discount prompt (F6 line / F7 invoice): % or ₫ as a segmented choice, one-click chips (5% / 10% / 20%, "bớt lẻ")
/// and a live "Giảm … → còn …" preview. The window lays itself out (<see cref="BaseEditDialog"/>), so nothing is
/// cut off with large fonts. State and texts come from the tested <see cref="DiscountDraft"/>.
/// </summary>
internal sealed class PosDiscountDialog : BaseEditDialog
{
    private const int ContentWidth = 380;

    private readonly DiscountDraft _draft;
    private readonly ModernSegmentedControl _mode;
    private readonly ModernNumericBox _value;
    private readonly FlowLayoutPanel _chips;
    private readonly FormNote _preview;
    private bool _syncing;

    public PosDiscountDialog(string title, decimal baseAmount, DiscountInput? current)
        : base(title, contentWidth: ContentWidth)
    {
        _draft = new DiscountDraft(baseAmount, current);
        ConfirmDiscard = false; // a prompt: Esc simply leaves the discount as it was
        SaveText = "Áp dụng";
        SaveButton.IconGlyph = Glyphs.Accept;

        AddNote(_draft.BaseText, NoteTone.Normal, FontRole.Body, FontStyle.Bold);
        _mode = AddField("Cách giảm", new ModernSegmentedControl());
        _mode.SetItems(DiscountDraft.ModeNames, _draft.ModeIndex);
        _value = AddField("Mức giảm", new ModernNumericBox { Minimum = 0 });
        _chips = AddField(null, new FlowLayoutPanel { WrapContents = true, Height = 36 }, fullWidth: true, track: false);
        _preview = AddNote(null, NoteTone.Muted, minLines: 2);

        var remove = AddFooterButton(new ModernButton
        {
            Text = "Bỏ giảm giá",
            Variant = ButtonVariant.Ghost,
            AutoFitWidth = true,
            Enabled = _draft.HadDiscount,
        });
        remove.Click += (_, _) =>
        {
            _draft.Clear();
            Discount = null;
            DialogResult = DialogResult.OK;
            Close();
        };

        _mode.SelectedIndexChanged += (_, _) =>
        {
            if (_syncing)
            {
                return;
            }

            _value.Commit();
            _draft.SetValue(_value.ValueOrZero);
            _draft.SetModeIndex(Math.Max(0, _mode.SelectedIndex));
            SyncValue();
            _value.Focus();
            _value.SelectAll();
        };
        _value.ValueChanged += (_, _) =>
        {
            if (_syncing)
            {
                return;
            }

            _draft.SetValue(_value.ValueOrZero);
            RenderPreview();
        };

        BuildChips();
        SyncValue();
    }

    /// <summary>Chosen discount; null when removed or zero.</summary>
    public DiscountInput? Discount { get; private set; }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _value.Focus();
        _value.SelectAll();
    }

    protected override Task<string?> SaveAsync()
    {
        _value.Commit();
        _draft.SetValue(_value.ValueOrZero);
        Discount = _draft.Result;
        return Task.FromResult<string?>(null);
    }

    private void BuildChips()
    {
        _chips.SuspendLayout();
        foreach (var chip in _draft.Chips)
        {
            var button = new ModernButton
            {
                Text = chip.Text,
                Variant = ButtonVariant.Secondary,
                AutoSize = true,
                Height = 30,
                Margin = new Padding(0, 0, 6, 6),
                TabStop = false,
            };
            button.Click += (_, _) =>
            {
                _draft.Apply(chip);
                SyncValue();
                _value.Focus();
                _value.SelectAll();
            };
            _chips.Controls.Add(button);
        }

        _chips.ResumeLayout(true);
        _chips.Visible = _chips.Controls.Count > 0;
        // Wrap the chips at the dialog width; the dialog re-lays out when the panel's height changes.
        _chips.Height = _chips.Controls.Count == 0
            ? 0
            : Math.Max(36, _chips.GetPreferredSize(new Size(ContentWidth, 0)).Height);
    }

    /// <summary>Copies the draft's mode and value into the inputs without echoing the change back.</summary>
    private void SyncValue()
    {
        _syncing = true;
        try
        {
            if (_mode.SelectedIndex != _draft.ModeIndex)
            {
                _mode.SelectedIndex = _draft.ModeIndex;
            }

            _value.Maximum = Math.Max(0, _draft.Maximum);
            _value.DecimalPlaces = _draft.DecimalPlaces;
            _value.AllowThousandsShortcut = !_draft.IsPercent;
            _value.SuffixText = _draft.Suffix;
            _value.Value = _draft.Value;
        }
        finally
        {
            _syncing = false;
        }

        RenderPreview();
    }

    private void RenderPreview()
    {
        var tone = _draft.IsLarge ? NoteTone.Warning : _draft.DiscountAmount > 0 ? NoteTone.Success : NoteTone.Muted;
        _preview.Set(_draft.Preview, tone);
    }
}
