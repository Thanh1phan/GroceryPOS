using System.Globalization;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Sales;
using GroceryPOS.Application.Shifts;
using GroceryPOS.Presentation.Mvp;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Presentation.Shifts;

/// <summary>The Mở ca dialog as seen by its presenter.</summary>
public interface IOpenShiftView : IView
{
    /// <summary>Commits a half-typed float and returns it (the currency box only applies its text on leave/Enter).</summary>
    decimal CommitFloat();
}

/// <summary>
/// Mở ca logic: the float hint (what the previous shift left, or the difference in amber) and the open call. When
/// the same user already opened a shift on another counter meanwhile, that shift is taken over instead of showing
/// "Bạn đang có ca … chưa kết thúc" with no way forward.
/// </summary>
public sealed class OpenShiftPresenter : Presenter<IOpenShiftView>
{
    public const string Title = "Mở ca bán hàng";

    private decimal _suggestedFloat;
    private string? _note;

    public OpenShiftPresenter(IServiceScopeFactory scopeFactory)
        : base(scopeFactory)
    {
    }

    public decimal SuggestedFloat => _suggestedFloat;

    public string CashierLine { get; private set; } = "Thu ngân: —";

    /// <summary>The opened shift (or the one opened elsewhere and taken over) once <see cref="SaveAsync"/> succeeded.</summary>
    public ShiftSummaryDto? Opened { get; private set; }

    /// <summary>Sets the float the previous shift left and the cashier's name; call before the view is built.</summary>
    public OpenShiftPresenter For(decimal suggestedFloat, string? cashierName)
    {
        _suggestedFloat = Math.Max(0, suggestedFloat);
        CashierLine = $"Thu ngân: {(string.IsNullOrWhiteSpace(cashierName) ? "—" : cashierName.Trim())}";
        Opened = null;
        return this;
    }

    /// <summary>Helper under the float box; <c>Warning</c> when the typed float differs from what the previous shift left.</summary>
    public (string Text, bool Warning) FloatHint(decimal typed)
    {
        var difference = typed - _suggestedFloat;
        if (_suggestedFloat > 0 && difference != 0)
        {
            var sign = difference > 0 ? "+" : "−";
            return ($"Ca trước để lại {Vnd.Format(_suggestedFloat)} – chênh {sign}{Vnd.Format(Math.Abs(difference))}", true);
        }

        return (_suggestedFloat > 0 ? $"Ca trước để lại két {Vnd.Format(_suggestedFloat)}" : "Ca trước không để lại tiền trong két", false);
    }

    public void SetNote(string? note) => _note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();

    /// <summary>Opens the shift; the message for the dialog's error banner, or null when done.</summary>
    public async Task<string?> SaveAsync()
    {
        var openingFloat = View.CommitFloat();
        var result = await UseAsync<IShiftService, Result<ShiftSummaryDto>>(s => s.OpenAsync(new OpenShiftRequest(openingFloat, _note)));
        if (result.IsSuccess)
        {
            Opened = result.Value;
            return null;
        }

        if (result.Error.Code != "conflict")
        {
            return result.Error.Message;
        }

        // Most likely opened on another counter meanwhile: take that shift over instead of a dead end.
        var current = await UseScopeAsync(async sp =>
        {
            var offset = (sp.GetService<SalesOptions>() ?? SalesOptions.Default).StoreUtcOffset;
            return (offset, result: await sp.GetRequiredService<IShiftService>().GetCurrentAsync());
        });
        if (current.result.IsFailure || current.result.Value.Current is not { } open)
        {
            return result.Error.Message;
        }

        Opened = open;
        if (ViewAlive)
        {
            var at = open.OpenedAt.ToOffset(current.offset).ToString("HH:mm", CultureInfo.InvariantCulture);
            View.ShowInfo(
                $"Bạn đã mở ca {open.Code} lúc {at} (tiền đầu ca {Vnd.Format(open.OpeningFloat)}), có thể trên máy khác. Tiếp tục với ca này.",
                Title);
        }

        return null;
    }
}
