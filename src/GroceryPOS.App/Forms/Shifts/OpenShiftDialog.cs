using GroceryPOS.Application.Shifts;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Shifts;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Inputs;

namespace GroceryPOS.App.Forms.Shifts;

/// <summary>
/// Mở ca: the opening float is pre-filled with the cash the previous shift left in the drawer, so the cashier
/// only confirms (or corrects) what they counted; a different amount is flagged in amber with the difference.
/// Passive MVP view of <see cref="OpenShiftPresenter"/>; on success <see cref="Opened"/> holds the shift.
/// </summary>
internal sealed class OpenShiftDialog : BaseEditDialog, IOpenShiftView
{
    private readonly OpenShiftPresenter _presenter;
    private readonly ModernCurrencyBox _float;

    public OpenShiftDialog(OpenShiftPresenter presenter)
        : base(OpenShiftPresenter.Title, contentWidth: 376)
    {
        _presenter = presenter;
        SaveText = "Mở ca";
        CancelDialogButton.Text = "Để sau";
        ConfirmDiscard = false; // "Để sau" only postpones: nothing typed is worth a prompt

        AddNote(presenter.CashierLine, NoteTone.Normal, style: FontStyle.Bold);
        AddNote("Đếm tiền trong két rồi xác nhận số tiền đầu ca.", NoteTone.Muted);
        _float = AddField("Tiền đầu ca", new ModernCurrencyBox { Value = presenter.SuggestedFloat });
        var note = AddField("Ghi chú", new ModernTextBox { PlaceholderText = "Không bắt buộc", MaxLength = 500 });

        _float.ValueChanged += (_, _) => ShowFloatHint();
        note.InnerTextBox.TextChanged += (_, _) => _presenter.SetNote(note.Text);
        _presenter.Attach(this);
        ShowFloatHint();
    }

    public ShiftSummaryDto? Opened => _presenter.Opened;

    bool IView.IsAlive => IsAlive;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _float.SelectAll();
    }

    protected override Task<string?> SaveAsync() => _presenter.SaveAsync();

    decimal IOpenShiftView.CommitFloat()
    {
        _float.Commit();
        return _float.ValueOrZero;
    }

    private void ShowFloatHint()
    {
        var (text, warning) = _presenter.FloatHint(_float.ValueOrZero);
        if (warning)
        {
            _float.SetWarning(text);
            return;
        }

        _float.ClearValidation();
        _float.HelperText = text;
    }

    void IView.ShowWarning(string message, string title) => ShowWarning(message, title);

    void IView.ShowInfo(string message, string title) => ShowInfo(message, title);

    bool IView.Confirm(string message, string title, string confirmText, bool danger) =>
        Confirm(message, title, confirmText, danger: danger);

    void IView.ToastSuccess(string message, string? title) => ToastSuccess(message, title);

    void IView.ToastError(string message, string? title) => ToastError(message, title);
}
