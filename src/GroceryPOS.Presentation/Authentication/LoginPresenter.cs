using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Authentication;
using GroceryPOS.Application.Common;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Presentation.Mvp;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Presentation.Authentication;

/// <summary>Per-machine memory of the sign-in form (the last account that signed in on this counter).</summary>
public interface ILoginPreferences
{
    string? LastUsername { get; }

    void RememberUsername(string username);
}

/// <summary>The Đăng nhập window as seen by its presenter.</summary>
public interface ILoginView : IView
{
    string Username { get; }

    string Password { get; }

    /// <summary>Fills the username box (the account remembered on this machine).</summary>
    void ShowUsername(string username);

    void ClearPassword();

    /// <summary>Focuses (or, before the window is shown, will focus) the username box and selects its text.</summary>
    void FocusUsername();

    /// <summary>Focuses (or, before the window is shown, will focus) the password box.</summary>
    void FocusPassword();
}

/// <summary>
/// Đăng nhập: remembers the last account of this machine (the cashier only types the password), checks for empty
/// boxes before asking the service, ignores a second Enter while signing in, and after repeated wrong passwords on the
/// same account warns how many attempts lock it – the service's message itself stays vague so it reveals nothing.
/// </summary>
public sealed class LoginPresenter : Presenter<ILoginView>
{
    private const string AuthInvalid = "auth.invalid";
    private const string AuthLocked = "auth.locked";
    private const string AuthInactive = "auth.inactive";

    private readonly LockoutPolicy _lockout;
    private readonly ILoginPreferences? _preferences;
    private string? _failedFor;
    private int _failures;

    public LoginPresenter(IServiceScopeFactory scopeFactory, LockoutPolicy lockout, ILoginPreferences? preferences = null)
        : base(scopeFactory)
    {
        _lockout = lockout ?? throw new ArgumentNullException(nameof(lockout));
        _preferences = preferences;
    }

    /// <summary>True while the credentials are being checked.</summary>
    public bool IsSigningIn { get; private set; }

    /// <summary>The signed-in session once <see cref="SignInAsync"/> succeeded (also stored in the session store).</summary>
    public UserSession? Session { get; private set; }

    /// <summary>Wrong passwords in a row typed in this window for the same account.</summary>
    public int ConsecutiveFailures => _failures;

    protected override void OnAttached()
    {
        if (_preferences?.LastUsername is { Length: > 0 } last)
        {
            View.ShowUsername(last);
            View.FocusPassword();
        }
        else
        {
            View.FocusUsername();
        }
    }

    /// <summary>
    /// Signs in with what the view shows. Null on success; otherwise the message for the error banner (empty while a
    /// sign-in is already running). The box that needs fixing is focused.
    /// </summary>
    public async Task<string?> SignInAsync()
    {
        if (IsSigningIn)
        {
            return string.Empty;
        }

        var username = (View.Username ?? string.Empty).Trim();
        if (username.Length == 0)
        {
            View.FocusUsername();
            return "Nhập tên đăng nhập.";
        }

        if (string.IsNullOrEmpty(View.Password))
        {
            View.FocusPassword();
            return "Nhập mật khẩu.";
        }

        IsSigningIn = true;
        Result<UserSession> result;
        try
        {
            var password = View.Password;
            result = await UseAsync<IAuthService, Result<UserSession>>(s => s.LoginAsync(username, password));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (ViewAlive)
            {
                View.FocusPassword();
            }

            return $"Không đăng nhập được ({ex.Message}). Thử lại; nếu vẫn lỗi, kiểm tra cơ sở dữ liệu hoặc liên hệ quản trị viên.";
        }
        finally
        {
            IsSigningIn = false;
        }

        if (result.IsSuccess)
        {
            Session = result.Value;
            _failures = 0;
            _preferences?.RememberUsername(result.Value.Username);
            return null;
        }

        if (!ViewAlive)
        {
            return result.Error.Message;
        }

        var key = username.ToLowerInvariant();
        if (!string.Equals(_failedFor, key, StringComparison.Ordinal))
        {
            _failedFor = key;
            _failures = 0;
        }

        switch (result.Error.Code)
        {
            case AuthInvalid:
                _failures++;
                View.ClearPassword();
                View.FocusPassword();
                return _failures >= 2 && _lockout.MaxFailedAttempts > 2
                    ? $"{result.Error.Message} Lưu ý: nhập sai {_lockout.MaxFailedAttempts} lần liên tiếp, tài khoản sẽ bị tạm khóa {FormatMinutes(_lockout.LockoutDuration)}."
                    : result.Error.Message;
            case AuthLocked:
                _failures = 0;
                View.ClearPassword();
                View.FocusUsername();
                return result.Error.Message;
            case AuthInactive:
                View.ClearPassword();
                View.FocusUsername();
                return result.Error.Message;
            default:
                View.FocusPassword();
                return result.Error.Message;
        }
    }

    private static string FormatMinutes(TimeSpan duration) =>
        duration.TotalMinutes >= 60 && duration.TotalMinutes % 60 == 0
            ? $"{(int)duration.TotalHours} giờ"
            : $"{Math.Max(1, (int)Math.Ceiling(duration.TotalMinutes))} phút";
}
