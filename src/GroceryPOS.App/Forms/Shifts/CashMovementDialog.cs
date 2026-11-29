using GroceryPOS.Application.Shifts;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Shifts;
using GroceryPOS.UI.Controls.Buttons;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Inputs;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms.Shifts;

/// <summary>
/// Thu / chi tiền mặt ngoài bán hàng on the cashier's open shift: direction, amount, reason (with one-click common
/// reasons) and a live "tiền trong két: trước → sau" line, so a pay-out larger than the drawer is caught before saving.
/// Passive MVP view of <see cref="CashMovementPresenter"/>; the state lives in its <see cref="CashMovementDraft"/>.
/// </summary>
internal sealed class CashMovementDialog : BaseEditDialog, ICashMovementView
{
    private readonly CashMovementPresenter _presenter;
    private readonly ModernSegmentedControl _type;
    private readonly FormNote _drawer;
    private readonly ModernCurrencyBox _amount;
    private readonly ModernTextBox _reason;
    private readonly FlowLayoutPanel _quickReasons;

    public CashMovementDialog(CashMovementPresenter presenter)
        : base(presenter.Title, contentWidth: 392)
    {
        _presenter = presenter;

        _type = AddField("Loại phiếu", new ModernSegmentedControl());
        _type.SetItems(CashMovementPresenter.TypeNames.ToArray(), presenter.TypeIndex);
        _drawer = AddNote(presenter.Draft.Preview, NoteTone.Muted);
        _amount = AddField("Số tiền", new ModernCurrencyBox { Minimum = 0 });
        _reason = AddField("Lý do", new ModernTextBox { PlaceholderText = "Bắt buộc – chọn nhanh bên dưới hoặc tự nhập", MaxLength = 200 });
        _quickReasons = AddField(null, new FlowLayoutPanel { Height = 72, WrapContents = true }, fullWidth: true, track: false);

        _type.SelectedIndexChanged += (_, _) =>
        {
            _presenter.SetTypeIndex(Math.Max(0, _type.SelectedIndex));
            _amount.ClearValidation();
            RenderReasons();
            Render();
        };
        _amount.ValueChanged += (_, _) =>
        {
            _presenter.SetAmount(_amount.ValueOrZero);
            _amount.ClearValidation();
            Render();
        };
        _reason.InnerTextBox.TextChanged += (_, _) =>
        {
            _presenter.SetReason(_reason.Text);
            _reason.ClearValidation();
        };

        _presenter.Attach(this);
        RenderReasons();
        Render();
    }

    public ShiftSummaryDto? Updated => _presenter.Updated;

    bool IView.IsAlive => IsAlive;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _amount.Select(); // the direction was chosen by the button that opened the dialog
    }

    protected override Task<string?> SaveAsync() => _presenter.SaveAsync();

    decimal ICashMovementView.CommitAmount()
    {
        _amount.Commit();
        return _amount.ValueOrZero;
    }

    void ICashMovementView.ShowAmountError(string message)
    {
        _amount.SetError(message);
        _amount.Focus();
    }

    void ICashMovementView.ShowReasonError(string message)
    {
        _reason.SetError(message);
        _reason.Focus();
    }

    void ICashMovementView.Render() => Render();

    private void RenderReasons()
    {
        _quickReasons.SuspendLayout();
        foreach (Control old in _quickReasons.Controls.Cast<Control>().ToList())
        {
            old.Dispose();
        }

        foreach (var reason in _presenter.Draft.QuickReasons)
        {
            var button = new ModernButton { Text = reason, Variant = ButtonVariant.Secondary, AutoSize = true, Height = 30, Margin = new Padding(0, 0, 6, 6), TabStop = false };
            button.Click += (_, _) =>
            {
                _reason.Text = reason;
                _reason.Focus();
            };
            _quickReasons.Controls.Add(button);
        }

        _quickReasons.ResumeLayout(true);
    }

    private void Render()
    {
        var (text, tone) = _presenter.Preview;
        _drawer.Set(text, tone.ToNoteTone());
        _type.Accent = _presenter.SaveIsDanger ? SegmentAccent.Danger : SegmentAccent.Primary;
        SaveText = _presenter.Draft.SaveText;
        SaveButton.Variant = _presenter.SaveIsDanger ? ButtonVariant.Danger : ButtonVariant.Primary;
    }

    void IView.ShowWarning(string message, string title) => ShowWarning(message, title);

    void IView.ShowInfo(string message, string title) => ShowInfo(message, title);

    bool IView.Confirm(string message, string title, string confirmText, bool danger) =>
        Confirm(message, title, confirmText, danger: danger);

    void IView.ToastSuccess(string message, string? title) => ToastSuccess(message, title);

    void IView.ToastError(string message, string? title) => ToastError(message, title);
}
