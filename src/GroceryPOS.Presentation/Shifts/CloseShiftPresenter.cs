using System.Globalization;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Sales;
using GroceryPOS.Application.Shifts;
using GroceryPOS.Domain.Shifts;
using GroceryPOS.Presentation.Mvp;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Presentation.Shifts;

/// <summary>The Kết ca count sheet as seen by its presenter.</summary>
public interface ICloseShiftView : IView
{
    /// <summary>Commits every half-typed box (counts, typed total, cash left) into the sheet.</summary>
    void CommitInputs();
}

/// <summary>
/// Kết ca logic over <see cref="CashCountSheet"/>: header, variance badge, the confirmation text and the close call.
/// The count sheet can stay open for minutes while the cashier counts, so before asking for confirmation the shift
/// is re-read: when a sale, refund or pay-out changed the expected cash meanwhile the sheet is updated (counts kept)
/// and the cashier reviews the new variance instead of confirming stale numbers; a shift already closed on another
/// machine is reported and its closing report returned. The service double-checks with
/// <see cref="CloseShiftRequest.ExpectedCash"/>, so a sale in the last second is caught too.
/// </summary>
public sealed class CloseShiftPresenter : Presenter<ICloseShiftView>
{
    private CashCountSheet? _sheet;
    private SalesOptions _options = SalesOptions.Default;

    public CloseShiftPresenter(IServiceScopeFactory scopeFactory)
        : base(scopeFactory)
    {
    }

    public CashCountSheet Sheet => _sheet ?? throw new InvalidOperationException("Call For(shift, …) before using the presenter.");

    public bool ClosingForSomeoneElse { get; private set; }

    public string Title => ClosingForSomeoneElse
        ? $"Kết ca hộ – {Sheet.Shift.Code} ({Sheet.Shift.UserName})"
        : $"Kết ca {Sheet.Shift.Code}";

    public string SaveText => ClosingForSomeoneElse ? "Kết ca hộ" : "Kết ca";

    /// <summary>Cashier, opening time, invoices and net revenue of the shift (follows refreshes).</summary>
    public string HeaderLine
    {
        get
        {
            var shift = Sheet.Shift;
            var opened = shift.OpenedAt.ToOffset(_options.StoreUtcOffset).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
            return $"Thu ngân: {shift.UserName}  ·  Mở ca: {opened}  ·  {shift.Totals.SalesCount} HĐ  ·  Doanh thu thuần {Vnd.Format(shift.Totals.NetRevenue)}";
        }
    }

    /// <summary>"+5.000 ₫" / "-5.000 ₫" / "0 ₫".</summary>
    public string VarianceAmountText => Sheet.Variance > 0 ? "+" + Vnd.Format(Sheet.Variance) : Vnd.Format(Sheet.Variance);

    /// <summary>Green when it matches, red when a note is required, amber otherwise.</summary>
    public Tone VarianceTone => Sheet.Variance switch
    {
        0 => Tone.Success,
        _ when Sheet.NoteRequired => Tone.Danger,
        _ => Tone.Warning,
    };

    public string NoteCountText => Sheet.Mode == CashCountMode.ByDenomination ? Sheet.NoteCount.ToString("#,0", Vnd.Culture) : "–";

    /// <summary>The "this cannot be undone" question before closing.</summary>
    public string ConfirmMessage
    {
        get
        {
            var sheet = Sheet;
            var variance = sheet.Variance == 0 ? ")" : $" {Vnd.Format(Math.Abs(sheet.Variance))})";
            return $"Kết ca với tiền mặt thực đếm {Vnd.Format(sheet.Counted)} ({sheet.VarianceLabel.ToLower(Vnd.Culture)}{variance}?\n"
                + $"Bàn giao {Vnd.Format(sheet.CashHandedOver)}, để lại két {Vnd.Format(sheet.CashLeftInDrawer)}.\n\nSau khi kết ca không thể sửa lại.";
        }
    }

    /// <summary>The closing report once <see cref="SaveAsync"/> succeeded (also when the shift was closed elsewhere).</summary>
    public ShiftSummaryDto? ClosedShift { get; private set; }

    /// <summary>True when the shift turned out to be closed on another machine (the report is someone else's close).</summary>
    public bool ClosedElsewhere { get; private set; }

    public CloseShiftPresenter For(ShiftSummaryDto shift, SalesOptions? options, bool closingForSomeoneElse)
    {
        ArgumentNullException.ThrowIfNull(shift);
        _options = options ?? SalesOptions.Default;
        _sheet = new CashCountSheet(shift, _options);
        ClosingForSomeoneElse = closingForSomeoneElse;
        ClosedShift = null;
        ClosedElsewhere = false;
        return this;
    }

    /// <summary>Closes the shift; the message for the error banner, empty when the user declined, or null when done.</summary>
    public async Task<string?> SaveAsync()
    {
        View.CommitInputs();
        if (Sheet.BuildRequest() is { IsFailure: true } invalid)
        {
            return invalid.Error.Message;
        }

        // Counting takes a while: make sure the variance about to be confirmed is still the real one.
        var fresh = await UseAsync<IShiftService, Result<ShiftSummaryDto>>(s => s.GetSummaryAsync(Sheet.Shift.ShiftId));
        if (!ViewAlive)
        {
            return string.Empty;
        }

        if (fresh.IsFailure)
        {
            return fresh.Error.Message;
        }

        if (CheckFresh(fresh.Value, Sheet.Expected) is { } changed)
        {
            return changed;
        }

        if (ClosedElsewhere)
        {
            return null;
        }

        if (!View.Confirm(ConfirmMessage, SaveText, SaveText))
        {
            return string.Empty;
        }

        var request = Sheet.BuildRequest();
        if (request.IsFailure)
        {
            return request.Error.Message;
        }

        var result = await UseAsync<IShiftService, Result<ShiftSummaryDto>>(s => s.CloseAsync(request.Value));
        if (result.IsSuccess)
        {
            ClosedShift = result.Value;
            return null;
        }

        if (result.Error.Code == ShiftErrors.ExpectedCashChangedCode || result.Error == ShiftErrors.AlreadyClosed)
        {
            var seen = Sheet.Expected;
            var again = await UseAsync<IShiftService, Result<ShiftSummaryDto>>(s => s.GetSummaryAsync(Sheet.Shift.ShiftId));
            if (again.IsSuccess && ViewAlive)
            {
                return CheckFresh(again.Value, seen) ?? (ClosedElsewhere ? null : result.Error.Message);
            }
        }

        return result.Error.Message;
    }

    /// <summary>
    /// Applies a fresh copy of the shift: null when nothing changed; otherwise the banner message (expected cash
    /// changed) or null after reporting a close made elsewhere (<see cref="ClosedShift"/> is then set).
    /// </summary>
    private string? CheckFresh(ShiftSummaryDto fresh, decimal seen)
    {
        if (fresh.Status != ShiftStatus.Open)
        {
            ClosedElsewhere = true;
            ClosedShift = fresh;
            View.ShowInfo($"Ca {fresh.Code} đã được kết trên máy khác. Số đếm của bạn không được lưu.", SaveText);
            return null;
        }

        if (!Sheet.RefreshShift(fresh))
        {
            return null;
        }

        return ShiftErrors.ExpectedCashChanged(seen, fresh.ExpectedCash).Message;
    }
}
