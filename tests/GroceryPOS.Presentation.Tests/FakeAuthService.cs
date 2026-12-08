using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Authentication;
using GroceryPOS.Application.Common;
using GroceryPOS.Presentation.Authentication;

namespace GroceryPOS.Presentation.Tests;

internal sealed class FakeAuthService : IAuthService
{
    public List<string> Calls { get; } = new();

    /// <summary>Errors returned by the next calls, in order (then success).</summary>
    public Queue<Error> Failures { get; } = new();

    public Exception? Throw { get; set; }

    public TaskCompletionSource? Gate { get; set; }

    public async Task<Result<UserSession>> LoginAsync(string username, string password, CancellationToken cancellationToken = default)
    {
        Calls.Add($"login:{username}:{password}");
        if (Gate is { } gate)
        {
            await gate.Task;
        }

        if (Throw is { } ex)
        {
            throw ex;
        }

        if (Failures.TryDequeue(out var error))
        {
            return error;
        }

        return new UserSession(1, username.ToLowerInvariant(), "Nguyễn Thị Lan", "Thu ngân", new HashSet<string>(), DateTimeOffset.UnixEpoch, false);
    }

    public Task<Result> ChangePasswordAsync(string currentPassword, string newPassword, CancellationToken cancellationToken = default)
    {
        Calls.Add($"change:{currentPassword}:{newPassword}");
        if (Throw is { } ex)
        {
            throw ex;
        }

        return Task.FromResult(Failures.TryDequeue(out var error) ? Result.Failure(error) : Result.Success());
    }

    public Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("logout");
        return Throw is { } ex ? Task.FromException(ex) : Task.CompletedTask;
    }
}

internal sealed class FakeLoginPreferences : ILoginPreferences
{
    public string? LastUsername { get; set; }

    public void RememberUsername(string username) => LastUsername = username;
}
