using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Authentication;
using GroceryPOS.Application.Common;
using GroceryPOS.Presentation.Authentication;
using GroceryPOS.Presentation.Mvp;

namespace GroceryPOS.Presentation.Tests;

public sealed class LoginPresenterTests
{
    private sealed class FakeLoginView : RecordingView, ILoginView
    {
        public string Username { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public string? Focused { get; private set; }

        public void ShowUsername(string username) => Username = username;

        public void ClearPassword() => Password = string.Empty;

        public void FocusUsername() => Focused = "username";

        public void FocusPassword() => Focused = "password";
    }

    private static (TestHost Host, LoginPresenter Presenter, FakeLoginView View) Create(string? remembered = null)
    {
        var host = new TestHost();
        host.LoginPreferences.LastUsername = remembered;
        var presenter = host.Get<LoginPresenter>();
        var view = new FakeLoginView();
        presenter.Attach(view);
        return (host, presenter, view);
    }

    [Fact]
    public void Remembered_account_is_filled_and_the_password_focused()
    {
        var (host, _, view) = Create("thungan1");
        using var _h = host;
        Assert.Equal("thungan1", view.Username);
        Assert.Equal("password", view.Focused);

        var (host2, _, view2) = Create();
        using var _h2 = host2;
        Assert.Equal(string.Empty, view2.Username);
        Assert.Equal("username", view2.Focused);
    }

    [Fact]
    public async Task Empty_boxes_are_caught_before_the_service()
    {
        var (host, presenter, view) = Create();
        using var _h = host;

        Assert.Equal("Nhập tên đăng nhập.", await presenter.SignInAsync());
        Assert.Equal("username", view.Focused);

        view.Username = "  admin ";
        Assert.Equal("Nhập mật khẩu.", await presenter.SignInAsync());
        Assert.Equal("password", view.Focused);
        Assert.Empty(host.Auth.Calls);
    }

    [Fact]
    public async Task Success_stores_the_session_and_remembers_the_account()
    {
        var (host, presenter, view) = Create();
        using var _h = host;
        view.Username = " ThuNgan1 ";
        view.Password = "matkhau123";

        Assert.Null(await presenter.SignInAsync());

        Assert.Equal(new[] { "login:ThuNgan1:matkhau123" }, host.Auth.Calls);
        Assert.Equal("thungan1", presenter.Session?.Username);
        Assert.Equal("thungan1", host.LoginPreferences.LastUsername);
    }

    [Fact]
    public async Task Wrong_password_clears_it_and_warns_about_lockout_from_the_second_try()
    {
        var (host, presenter, view) = Create();
        using var _h = host;
        view.Username = "admin";
        host.Auth.Failures.Enqueue(AuthErrors.InvalidCredentials);
        host.Auth.Failures.Enqueue(AuthErrors.InvalidCredentials);

        view.Password = "sai1";
        Assert.Equal(AuthErrors.InvalidCredentials.Message, await presenter.SignInAsync());
        Assert.Equal(string.Empty, view.Password);
        Assert.Equal("password", view.Focused);

        view.Password = "sai2";
        var second = await presenter.SignInAsync();
        Assert.StartsWith(AuthErrors.InvalidCredentials.Message, second);
        Assert.Contains("nhập sai 5 lần liên tiếp, tài khoản sẽ bị tạm khóa 15 phút", second);
        Assert.Equal(2, presenter.ConsecutiveFailures);
        Assert.Null(host.LoginPreferences.LastUsername);
    }

    [Fact]
    public async Task Failures_are_counted_per_account()
    {
        var (host, presenter, view) = Create();
        using var _h = host;
        host.Auth.Failures.Enqueue(AuthErrors.InvalidCredentials);
        host.Auth.Failures.Enqueue(AuthErrors.InvalidCredentials);

        view.Username = "admin";
        view.Password = "x";
        await presenter.SignInAsync();
        view.Username = "thungan1";
        view.Password = "y";
        Assert.Equal(AuthErrors.InvalidCredentials.Message, await presenter.SignInAsync());
        Assert.Equal(1, presenter.ConsecutiveFailures);
    }

    [Fact]
    public async Task Locked_and_inactive_accounts_focus_the_username()
    {
        var (host, presenter, view) = Create();
        using var _h = host;
        var locked = AuthErrors.LockedOut(DateTimeOffset.UnixEpoch.AddMinutes(10), DateTimeOffset.UnixEpoch);
        host.Auth.Failures.Enqueue(locked);
        host.Auth.Failures.Enqueue(AuthErrors.Inactive);
        view.Username = "admin";

        view.Password = "x";
        Assert.Equal(locked.Message, await presenter.SignInAsync());
        Assert.Equal("username", view.Focused);
        Assert.Equal(string.Empty, view.Password);

        view.Password = "x";
        Assert.Equal(AuthErrors.Inactive.Message, await presenter.SignInAsync());
        Assert.Equal("username", view.Focused);
    }

    [Fact]
    public async Task Second_submit_while_signing_in_is_ignored()
    {
        var (host, presenter, view) = Create();
        using var _h = host;
        host.Auth.Gate = new TaskCompletionSource();
        view.Username = "admin";
        view.Password = "matkhau123";

        var first = presenter.SignInAsync();
        Assert.True(presenter.IsSigningIn);
        Assert.Equal(string.Empty, await presenter.SignInAsync());
        host.Auth.Gate.SetResult();

        Assert.Null(await first);
        Assert.Single(host.Auth.Calls);
        Assert.False(presenter.IsSigningIn);
    }

    [Fact]
    public async Task Database_failure_becomes_a_message()
    {
        var (host, presenter, view) = Create();
        using var _h = host;
        host.Auth.Throw = new InvalidOperationException("database is locked");
        view.Username = "admin";
        view.Password = "matkhau123";

        var message = await presenter.SignInAsync();

        Assert.Contains("database is locked", message);
        Assert.False(presenter.IsSigningIn);
    }
}

public sealed class ChangePasswordPresenterTests
{
    private sealed class FakeChangeView : RecordingView, IChangePasswordView
    {
        public string CurrentPassword { get; set; } = string.Empty;
        public string NewPassword { get; set; } = string.Empty;
        public string ConfirmPassword { get; set; } = string.Empty;
        public PasswordField? Focused { get; private set; }
        public int Renders { get; private set; }

        public void RenderRules() => Renders++;

        public void ClearField(PasswordField field)
        {
            if (field == PasswordField.Current)
            {
                CurrentPassword = string.Empty;
            }
        }

        public void FocusField(PasswordField field) => Focused = field;
    }

    private static (TestHost Host, ChangePasswordPresenter Presenter, FakeChangeView View) Create(bool mandatory = false)
    {
        var host = new TestHost();
        host.CurrentUser.Session = new UserSession(2, "thungan1", "Nguyễn Thị Lan", "Thu ngân", new HashSet<string>(), DateTimeOffset.UnixEpoch, mandatory);
        var presenter = host.Get<ChangePasswordPresenter>().For(mandatory);
        var view = new FakeChangeView();
        presenter.Attach(view);
        return (host, presenter, view);
    }

    [Fact]
    public void Texts_follow_the_mode()
    {
        var (host, presenter, _) = Create(mandatory: true);
        using var _h = host;
        Assert.Equal("Đăng xuất", presenter.LeaveText);
        Assert.Contains("mật khẩu tạm", presenter.IntroText);
        Assert.Equal("Tài khoản: thungan1 – Nguyễn Thị Lan (Thu ngân)", presenter.AccountText);

        var (host2, presenter2, _) = Create();
        using var _h2 = host2;
        Assert.Equal("Hủy", presenter2.LeaveText);
    }

    [Fact]
    public void Checklist_ticks_rules_while_typing_and_stays_neutral_until_a_save()
    {
        var (host, presenter, view) = Create();
        using var _h = host;
        Assert.All(presenter.Rules, r => Assert.Equal(Tone.Muted, r.Tone));
        Assert.Equal(4, presenter.Rules.Count);

        view.CurrentPassword = "cu123456";
        view.NewPassword = "moi12345";
        presenter.Refresh();
        Assert.Equal(new[] { true, true, true, false }, presenter.Rules.Select(r => r.Met));
        Assert.Equal("✓", presenter.Rules[0].Mark);
        Assert.Equal(Tone.Muted, presenter.Rules[3].Tone);
        Assert.Equal(1, view.Renders);

        view.ConfirmPassword = "moi12345";
        Assert.True(presenter.AllRulesMet);

        view.NewPassword = "cu123456";
        view.ConfirmPassword = "cu123456";
        Assert.False(presenter.Rules[2].Met);
    }

    [Fact]
    public async Task Failed_rules_turn_red_after_a_save_attempt_and_the_blocking_box_is_focused()
    {
        var (host, presenter, view) = Create();
        using var _h = host;

        Assert.Equal("Nhập mật khẩu hiện tại.", await presenter.SaveAsync());
        Assert.Equal(PasswordField.Current, view.Focused);
        Assert.Equal("✗", presenter.Rules[0].Mark);
        Assert.Equal(Tone.Danger, presenter.Rules[0].Tone);

        view.CurrentPassword = "cu123456";
        view.NewPassword = "ngan1";
        Assert.Equal(PasswordPolicy.Validate("ngan1"), await presenter.SaveAsync());
        Assert.Equal(PasswordField.New, view.Focused);

        view.NewPassword = "cu123456";
        Assert.Equal(AuthErrors.SamePassword.Message, await presenter.SaveAsync());
        Assert.Equal(PasswordField.New, view.Focused);

        view.NewPassword = "moi12345";
        view.ConfirmPassword = "moi1234";
        Assert.Equal("Mật khẩu nhập lại chưa khớp với mật khẩu mới.", await presenter.SaveAsync());
        Assert.Equal(PasswordField.Confirm, view.Focused);
        Assert.Empty(host.Auth.Calls);
    }

    [Fact]
    public async Task Saves_through_the_service()
    {
        var (host, presenter, view) = Create();
        using var _h = host;
        view.CurrentPassword = "cu123456";
        view.NewPassword = "moi12345";
        view.ConfirmPassword = "moi12345";

        Assert.Null(await presenter.SaveAsync());
        Assert.Equal(new[] { "change:cu123456:moi12345" }, host.Auth.Calls);
    }

    [Fact]
    public async Task Wrong_current_password_clears_that_box_only()
    {
        var (host, presenter, view) = Create();
        using var _h = host;
        host.Auth.Failures.Enqueue(AuthErrors.WrongCurrentPassword);
        view.CurrentPassword = "nham1234";
        view.NewPassword = "moi12345";
        view.ConfirmPassword = "moi12345";

        Assert.Equal(AuthErrors.WrongCurrentPassword.Message, await presenter.SaveAsync());
        Assert.Equal(string.Empty, view.CurrentPassword);
        Assert.Equal("moi12345", view.NewPassword);
        Assert.Equal(PasswordField.Current, view.Focused);
    }

    [Fact]
    public async Task Service_exception_becomes_a_message_and_sign_out_never_throws()
    {
        var (host, presenter, view) = Create(mandatory: true);
        using var _h = host;
        host.Auth.Throw = new InvalidOperationException("disk full");
        view.CurrentPassword = "cu123456";
        view.NewPassword = "moi12345";
        view.ConfirmPassword = "moi12345";

        Assert.Contains("disk full", await presenter.SaveAsync());
        await presenter.SignOutAsync();
        Assert.Equal("logout", host.Auth.Calls[^1]);
    }
}
