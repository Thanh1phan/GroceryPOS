using GroceryPOS.Application.Common;
using GroceryPOS.Application.Shifts;
using GroceryPOS.Domain.Shifts;
using GroceryPOS.Presentation.Mvp;

namespace GroceryPOS.Presentation.Shifts;

/// <summary>The Thu / chi tiền mặt dialog as seen by its presenter.</summary>
public interface ICashMovementView : IView
{
    /// <summary>Commits a half-typed amount and returns it.</summary>
    decimal CommitAmount();

    /// <summary>Marks the amount box invalid and focuses it.</summary>
    void ShowAmountError(string message);

    /// <summary>Marks the reason box invalid and focuses it.</summary>
    void ShowReasonError(string message);

    /// <summary>Redraws the drawer preview and buttons from the presenter (the drawer balance was refreshed).</summary>
    void Render();
}

/// <summary>
/// Thu / chi tiền mặt logic over <see cref="CashMovementDraft"/>: direction, quick reasons, the live drawer preview
/// and the save call. A refused save re-reads the shift so the preview shows the drawer as it is now (another
/// pay-out or a cash refund at the same counter) – or says the shift was closed meanwhile.
/// </summary>
public sealed class CashMovementPresenter : Presenter<ICashMovementView>
{
    public static readonly IReadOnlyList<CashMovementType> Types = [CashMovementType.PayIn, CashMovementType.PayOut];

    public static readonly IReadOnlyList<string> TypeNames = ["Nộp tiền vào két", "Chi tiền từ két"];

    private CashMovementDraft? _draft;
    private ShiftSummaryDto? _shift;

    public CashMovementPresenter(Microsoft.Extensions.DependencyInjection.IServiceScopeFactory scopeFactory)
        : base(scopeFactory)
    {
    }

    public CashMovementDraft Draft => _draft ?? throw new InvalidOperationException("Call For(shift, type) before using the presenter.");

    public string Title => $"Thu / chi tiền mặt – ca {_shift?.Code}";

    /// <summary>The shift after the movement, once <see cref="SaveAsync"/> succeeded.</summary>
    public ShiftSummaryDto? Updated { get; private set; }

    public int TypeIndex => Types.ToList().IndexOf(Draft.Type);

    public bool SaveIsDanger => Draft.IsPayOut;

    /// <summary>The "tiền trong két: trước → sau" line: red when a pay-out would overdraw the drawer.</summary>
    public (string Text, Tone Tone) Preview =>
        (Draft.Preview, Draft.IsPayOut && Draft.DrawerAfter < 0 ? Tone.Danger : Draft.Amount > 0 ? Tone.Normal : Tone.Muted);

    public CashMovementPresenter For(ShiftSummaryDto shift, CashMovementType type)
    {
        ArgumentNullException.ThrowIfNull(shift);
        _shift = shift;
        _draft = new CashMovementDraft(shift.ExpectedCash, type);
        Updated = null;
        return this;
    }

    public void SetTypeIndex(int index) => Draft.SetType(Types[Math.Clamp(index, 0, Types.Count - 1)]);

    public void SetAmount(decimal amount) => Draft.SetAmount(amount);

    public void SetReason(string? reason) => Draft.SetReason(reason);

    /// <summary>Records the movement; the message for the dialog's error banner, empty when a field shows the problem, or null when saved.</summary>
    public async Task<string?> SaveAsync()
    {
        Draft.SetAmount(View.CommitAmount());
        if (Draft.AmountError is { } amountError)
        {
            View.ShowAmountError(amountError);
            return string.Empty;
        }

        if (Draft.ReasonError is { } reasonError)
        {
            View.ShowReasonError(reasonError);
            return string.Empty;
        }

        var request = Draft.BuildRequest();
        if (request.IsFailure)
        {
            return request.Error.Message;
        }

        var result = await UseAsync<IShiftService, Result<ShiftSummaryDto>>(s => s.RecordCashMovementAsync(request.Value));
        if (result.IsSuccess)
        {
            Updated = result.Value;
            return null;
        }

        // Refresh the drawer so the preview and the next attempt use today's numbers.
        var current = await UseAsync<IShiftService, Result<CurrentShiftDto>>(s => s.GetCurrentAsync());
        if (current.IsSuccess && ViewAlive)
        {
            if (current.Value.Current is not { } shift || shift.ShiftId != _shift!.ShiftId)
            {
                return $"Ca {_shift!.Code} không còn mở (có thể đã được kết ca hộ). Đóng cửa sổ này và mở ca mới.";
            }

            _shift = shift;
            Draft.RefreshDrawer(shift.ExpectedCash);
            View.Render();
        }

        return result.Error.Message;
    }
}
