using GroceryPOS.Application.Inventory;
using GroceryPOS.Presentation.Inventory;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.UI.Controls.Buttons;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Inputs;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms.Inventory;

/// <summary>
/// Hủy hàng hết hạn for one lot: lot and expiry, quantity found on the shelf (the whole lot by default), note and
/// a live preview in red. Passive MVP view of <see cref="LotWriteOffPresenter"/>.
/// </summary>
internal sealed class LotWriteOffDialog : BaseEditDialog, ILotWriteOffView
{
    private readonly LotWriteOffPresenter _presenter;
    private readonly ModernNumericBox _quantity;
    private readonly ModernTextBox _note;
    private readonly FormNote _preview;

    public LotWriteOffDialog(LotWriteOffPresenter presenter)
        : base(LotWriteOffPresenter.Title, columns: 1, contentWidth: 432)
    {
        _presenter = presenter;
        SaveText = "Hủy hàng";

        AddNote(presenter.Heading, role: FontRole.Subtitle, style: FontStyle.Bold);
        AddNote(presenter.LotText, NoteTone.Danger);
        AddNote(presenter.LotStockText, NoteTone.Muted);
        _quantity = AddField(presenter.QuantityCaption, new ModernNumericBox
        {
            DecimalPlaces = 3,
            Minimum = 0,
            Maximum = Math.Max(presenter.Lot.Quantity, 1),
            Value = presenter.Quantity,
        });
        _note = AddField("Ghi chú", new ModernTextBox { MaxLength = 300, PlaceholderText = "Ví dụ: bỏ khỏi kệ, trả lại NCC không được…" });
        _preview = AddNote(null, minLines: 2);

        _quantity.ValueChanged += (_, _) =>
        {
            _presenter.SetQuantity(_quantity.ValueOrZero);
            Render();
        };
        _note.InnerTextBox.TextChanged += (_, _) => _presenter.SetNote(_note.Text);

        _presenter.Attach(this);
        Render();
    }

    /// <summary>The saved write-off once the dialog closed with OK.</summary>
    public LotWriteOffResult? WrittenOff => _presenter.WrittenOff;

    bool IView.IsAlive => IsAlive;

    protected override bool CanSave => _presenter.CanSave;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _quantity.Select();
    }

    protected override Task<string?> SaveAsync() => _presenter.SaveAsync();

    decimal ILotWriteOffView.CommitQuantity()
    {
        _quantity.Commit();
        return _quantity.ValueOrZero;
    }

    void ILotWriteOffView.FocusQuantity() => _quantity.Select();

    private void Render()
    {
        var (text, tone) = _presenter.Preview;
        _preview.Set(text, tone.ToNoteTone());
        if (!IsSaving)
        {
            SaveButton.Enabled = _presenter.CanSave;
        }

        SaveButton.Variant = ButtonVariant.Danger;
    }

    void IView.ShowWarning(string message, string title) => ShowWarning(message, title);

    void IView.ShowInfo(string message, string title) => ShowInfo(message, title);

    bool IView.Confirm(string message, string title, string confirmText, bool danger) =>
        Confirm(message, title, confirmText, danger: danger);

    void IView.ToastSuccess(string message, string? title) => ToastSuccess(message, title);

    void IView.ToastError(string message, string? title) => ToastError(message, title);
}
