using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Authentication;
using GroceryPOS.Application.Common;
using GroceryPOS.Presentation.Mvp;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Presentation.Authentication;

/// <summary>A box of the Đổi mật khẩu dialog.</summary>
public enum PasswordField
{
    Current,
    New,
    Confirm,
}

/// <summary>One line of the live checklist: the rule, its mark (✓ met, ✗ failed after a save attempt, • pending) and colour.</summary>
public sealed record PasswordRuleLine(string Text, string Mark, Tone Tone, bool Met);

/// <summary>The Đổi mật khẩu dialog as seen by its presenter.</summary>
public interface IChangePasswordView : IView
{
    string CurrentPassword { get; }

    string NewPassword { get; }

    string ConfirmPassword { get; }

    /// <summary>Redraws the checklist from <see cref="ChangePasswordPresenter.Rules"/>.</summary>
    void RenderRules();

    void ClearField(PasswordField field);

    void FocusField(PasswordField field);
}

/// <summary>
/// Đổi mật khẩu, voluntary (user menu) or mandatory (first sign-in with a temporary password). The requirements are a
/// checklist ticked off while typing instead of an error after the fact; the first box that blocks saving is focused;
/// a wrong current password clears just that box. The mandatory dialog cannot be skipped: leaving it signs out.
/// </summary>
public sealed class ChangePasswordPresenter : Presenter<IChangePasswordView>
{
    private readonly ICurrentUser _currentUser;
    private bool _attempted;
    private bool _saving;

    public ChangePasswordPresenter(IServiceScopeFactory scopeFactory, ICurrentUser currentUser)
        : base(scopeFactory)
    {
        _currentUser = currentUser ?? throw new ArgumentNullException(nameof(currentUser));
    }

    /// <summary>True when the account must change its password before using the app.</summary>
    public bool Mandatory { get; private set; }

    public ChangePasswordPresenter For(bool mandatory)
    {
        Mandatory = mandatory;
        return this;
    }

    /// <summary>"Tài khoản: thungan1 – Nguyễn Thị Lan (Thu ngân)".</summary>
    public string AccountText => _currentUser.Session is { } s
        ? $"Tài khoản: {s.Username} – {s.FullName} ({s.RoleName})"
        : string.Empty;

    public string IntroText => Mandatory
        ? "Bạn đang dùng mật khẩu tạm do quản trị viên cấp. Hãy đặt mật khẩu riêng để tiếp tục làm việc."
        : "Nhập mật khẩu hiện tại và mật khẩu mới.";

    /// <summary>Footer text of the leave button: signing out for the mandatory dialog.</summary>
    public string LeaveText => Mandatory ? "Đăng xuất" : "Hủy";

    /// <summary>The requirements for the new password and whether what is typed meets them.</summary>
    public IReadOnlyList<PasswordRuleLine> Rules => BuildRules();

    /// <summary>True when every rule is met (the save button may still be pressed to see why not).</summary>
    public bool AllRulesMet => Rules.All(r => r.Met);

    /// <summary>Called by the view whenever one of the boxes changes.</summary>
    public void Refresh()
    {
        if (ViewAlive)
        {
            View.RenderRules();
        }
    }

    /// <summary>
    /// Changes the password. Null on success, otherwise the message for the error banner (empty while already saving);
    /// the box to fix is focused.
    /// </summary>
    public async Task<string?> SaveAsync()
    {
        if (_saving)
        {
            return string.Empty;
        }

        _attempted = true;
        Refresh();
        var current = View.CurrentPassword ?? string.Empty;
        var next = View.NewPassword ?? string.Empty;
        if (current.Length == 0)
        {
            View.FocusField(PasswordField.Current);
            return "Nhập mật khẩu hiện tại.";
        }

        if (PasswordPolicy.Validate(next) is { } policyError)
        {
            View.FocusField(PasswordField.New);
            return policyError;
        }

        if (next == current)
        {
            View.FocusField(PasswordField.New);
            return AuthErrors.SamePassword.Message;
        }

        if (View.ConfirmPassword != next)
        {
            View.FocusField(PasswordField.Confirm);
            return "Mật khẩu nhập lại chưa khớp với mật khẩu mới.";
        }

        _saving = true;
        Result result;
        try
        {
            result = await UseAsync<IAuthService, Result>(s => s.ChangePasswordAsync(current, next));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return $"Không đổi được mật khẩu ({ex.Message}). Thử lại.";
        }
        finally
        {
            _saving = false;
        }

        if (result.IsSuccess)
        {
            return null;
        }

        if (ViewAlive)
        {
            if (result.Error == AuthErrors.WrongCurrentPassword)
            {
                View.ClearField(PasswordField.Current);
                View.FocusField(PasswordField.Current);
            }
            else if (result.Error == AuthErrors.SamePassword || result.Error.Code == "validation")
            {
                View.FocusField(PasswordField.New);
            }
        }

        return result.Error.Message;
    }

    /// <summary>Leaving the mandatory dialog: signs the account out so the sign-in window comes back.</summary>
    public async Task SignOutAsync()
    {
        try
        {
            await UseAsync<IAuthService, bool>(async s =>
            {
                await s.LogoutAsync();
                return true;
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The audit entry could not be written; the session must still end.
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private List<PasswordRuleLine> BuildRules()
    {
        var current = ViewAlive ? View.CurrentPassword ?? string.Empty : string.Empty;
        var next = ViewAlive ? View.NewPassword ?? string.Empty : string.Empty;
        var confirm = ViewAlive ? View.ConfirmPassword ?? string.Empty : string.Empty;

        var lines = PasswordPolicy.Check(next).Select(r => Line(r.Text, r.Met)).ToList();
        lines.Add(Line("Khác mật khẩu hiện tại", next.Length > 0 && next != current));
        lines.Add(Line("Nhập lại khớp mật khẩu mới", confirm.Length > 0 && confirm == next));
        return lines;
    }

    /// <summary>Met rules turn green at once; unmet ones stay neutral (no red while still typing) until a save was tried.</summary>
    private PasswordRuleLine Line(string text, bool met) =>
        met ? new PasswordRuleLine(text, "✓", Tone.Success, true)
        : _attempted ? new PasswordRuleLine(text, "✗", Tone.Danger, false)
        : new PasswordRuleLine(text, "•", Tone.Muted, false);
}
