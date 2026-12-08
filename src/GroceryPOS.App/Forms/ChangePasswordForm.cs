using GroceryPOS.Presentation.Authentication;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Inputs;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms;

/// <summary>
/// Đổi mật khẩu – passive MVP view of <see cref="ChangePasswordPresenter"/>, shown from the user menu or, mandatory,
/// right after signing in with a temporary password. Laid out by <see cref="BaseEditDialog"/>: the requirements are a
/// live checklist under the boxes (✓ as they are met), each box can reveal what was typed and warns about Caps Lock.
/// The mandatory dialog cannot be dismissed: its leave button, Esc and the title-bar close all sign out instead.
/// </summary>
public sealed class ChangePasswordForm : BaseEditDialog, IChangePasswordView
{
    private readonly ChangePasswordPresenter _presenter;
    private readonly ModernPasswordBox _current;
    private readonly ModernPasswordBox _new;
    private readonly ModernPasswordBox _confirm;
    private readonly List<FormNote> _rules = new();
    private bool _signingOut;
    private bool _signedOut;

    public ChangePasswordForm(ChangePasswordPresenter presenter)
        : base("Đổi mật khẩu", contentWidth: 360)
    {
        _presenter = presenter;
        ConfirmDiscard = false; // typed passwords are not worth a "discard changes?" question
        SaveText = "Lưu mật khẩu";
        CancelText = presenter.LeaveText;
        if (presenter.Mandatory)
        {
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true; // shown before the main window exists
            Icon = Hosting.AppInfo.Icon ?? Icon;
        }

        AddNote(presenter.IntroText, presenter.Mandatory ? NoteTone.Warning : NoteTone.Muted);
        if (presenter.AccountText.Length > 0)
        {
            AddNote(presenter.AccountText, NoteTone.Normal, FontRole.Body, FontStyle.Bold);
        }

        _current = AddField("Mật khẩu hiện tại", new ModernPasswordBox(), track: false);
        _new = AddField("Mật khẩu mới", new ModernPasswordBox(), track: false);
        _confirm = AddField("Nhập lại mật khẩu mới", new ModernPasswordBox(), track: false);
        foreach (var _ in presenter.Rules)
        {
            _rules.Add(AddNote(null, NoteTone.Muted, FontRole.Caption));
        }

        _current.TextChanged += (_, _) => _presenter.Refresh();
        _new.TextChanged += (_, _) => _presenter.Refresh();
        _confirm.TextChanged += (_, _) => _presenter.Refresh();
        _current.EnterPressed += (_, _) => _new.Focus();
        _new.EnterPressed += (_, _) => _confirm.Focus();
        AcceptButton = null; // Enter walks the boxes; in the last one it saves
        _confirm.EnterPressed += (_, _) => SaveButton.PerformClick();

        _presenter.Attach(this);
        RenderRules();
    }

    string IChangePasswordView.CurrentPassword => _current.Text;

    string IChangePasswordView.NewPassword => _new.Text;

    string IChangePasswordView.ConfirmPassword => _confirm.Text;

    bool IView.IsAlive => IsAlive;

    protected override Task<string?> SaveAsync() => _presenter.SaveAsync();

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_presenter.Mandatory && DialogResult != DialogResult.OK && !_signedOut && !IsSaving && e.CloseReason == CloseReason.UserClosing)
        {
            // Leaving without a new password ends the session (the sign-in window comes back).
            e.Cancel = true;
            if (!_signingOut)
            {
                _signingOut = true;
                _ = SignOutAndCloseAsync();
            }

            return;
        }

        base.OnFormClosing(e);
    }

    public void RenderRules()
    {
        var rules = _presenter.Rules;
        for (var i = 0; i < _rules.Count && i < rules.Count; i++)
        {
            _rules[i].Set($"{rules[i].Mark}  {rules[i].Text}", rules[i].Tone.ToNoteTone());
        }
    }

    void IChangePasswordView.ClearField(PasswordField field) => Box(field).Reset();

    void IChangePasswordView.FocusField(PasswordField field)
    {
        var box = Box(field);
        box.Focus();
        box.SelectAll();
    }

    void IView.ShowWarning(string message, string title) => ShowWarning(message, title);

    void IView.ShowInfo(string message, string title) => ShowInfo(message, title);

    bool IView.Confirm(string message, string title, string confirmText, bool danger) =>
        Confirm(message, title, confirmText, danger: danger);

    void IView.ToastSuccess(string message, string? title) => ToastSuccess(message, title);

    void IView.ToastError(string message, string? title) => ToastError(message, title);

    private async Task SignOutAndCloseAsync()
    {
        UseWaitCursor = true;
        await _presenter.SignOutAsync();
        _signedOut = true;
        if (IsAlive)
        {
            DialogResult = DialogResult.Cancel;
            Close();
        }
    }

    private ModernPasswordBox Box(PasswordField field) => field switch
    {
        PasswordField.Current => _current,
        PasswordField.New => _new,
        _ => _confirm,
    };
}
