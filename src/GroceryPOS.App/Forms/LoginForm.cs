using GroceryPOS.Presentation.Authentication;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Inputs;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms;

/// <summary>
/// Sign-in window – passive MVP view of <see cref="LoginPresenter"/>. On success the session is already stored in
/// <c>IUserSessionStore</c>; the caller reads it from there. Laid out by <see cref="BaseEditDialog"/> (no fixed
/// positions): captions, a wrapped error banner and the footer size the window, so a long lockout message or a large
/// system font no longer runs into the button. Enter in the username box moves to the password (or signs in when it is
/// already filled); Enter in the password box signs in; Thoát leaves the app.
/// </summary>
public sealed class LoginForm : BaseEditDialog, ILoginView
{
    private readonly LoginPresenter _presenter;
    private readonly ModernTextBox _username;
    private readonly ModernPasswordBox _password;
    private Control? _pendingFocus;

    public LoginForm(LoginPresenter presenter)
        : base("GroceryPOS - Đăng nhập", contentWidth: 340)
    {
        _presenter = presenter;
        Icon = Hosting.AppInfo.Icon ?? Icon;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true; // the first window of the app
        ConfirmDiscard = false;
        CloseOnEscape = false; // a stray Esc must not quit the app at the counter; Thoát does
        SaveText = "Đăng nhập";
        CancelText = "Thoát";
        SaveButton.IconGlyph = null;
        AcceptButton = null; // Enter is handled per box (username → password → sign in)

        AddNote("GroceryPOS", NoteTone.Normal, FontRole.Headline, FontStyle.Bold);
        AddNote("Đăng nhập để tiếp tục", NoteTone.Muted);
        _username = AddField("Tên đăng nhập", new ModernTextBox
        {
            IconGlyph = Glyphs.Contact,
            PlaceholderText = "VD: thungan1",
            ReserveMessageSpace = false,
        }, track: false);
        _password = AddField("Mật khẩu", new ModernPasswordBox { PlaceholderText = "Mật khẩu" }, track: false);
        AddNote($"Phiên bản {Hosting.AppInfo.Version}", NoteTone.Muted, FontRole.Caption);

        _username.EnterPressed += (_, _) =>
        {
            if (_password.Text.Length == 0)
            {
                _password.Focus();
            }
            else
            {
                SaveButton.PerformClick();
            }
        };
        _password.EnterPressed += (_, _) => SaveButton.PerformClick();

        _presenter.Attach(this);
    }

    string ILoginView.Username => _username.Text;

    string ILoginView.Password => _password.Text;

    bool IView.IsAlive => IsAlive;

    protected override Task<string?> SaveAsync() => _presenter.SignInAsync();

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e); // focuses the first box…
        if (_pendingFocus is { } target)
        {
            _pendingFocus = null;
            target.Focus(); // …unless the presenter asked for the password (remembered account)
        }
    }

    void ILoginView.ShowUsername(string username) => _username.Text = username;

    void ILoginView.ClearPassword() => _password.Reset();

    void ILoginView.FocusUsername()
    {
        if (Visible)
        {
            _username.Focus();
            _username.SelectAll();
        }
        else
        {
            _pendingFocus = _username;
        }
    }

    void ILoginView.FocusPassword()
    {
        if (Visible)
        {
            _password.Focus();
        }
        else
        {
            _pendingFocus = _password;
        }
    }

    void IView.ShowWarning(string message, string title) => ShowWarning(message, title);

    void IView.ShowInfo(string message, string title) => ShowInfo(message, title);

    bool IView.Confirm(string message, string title, string confirmText, bool danger) =>
        Confirm(message, title, confirmText, danger: danger);

    void IView.ToastSuccess(string message, string? title) => ToastSuccess(message, title);

    void IView.ToastError(string message, string? title) => ToastError(message, title);
}
