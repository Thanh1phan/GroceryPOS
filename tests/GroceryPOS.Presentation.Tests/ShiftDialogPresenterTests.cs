using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Sales;
using GroceryPOS.Application.Shifts;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Shifts;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Shifts;

namespace GroceryPOS.Presentation.Tests;

/// <summary>Mở ca, Thu / chi tiền mặt and Kết ca dialogs.</summary>
public sealed class ShiftDialogPresenterTests
{
    private static readonly TimeSpan Vn = TimeSpan.FromHours(7);

    private static readonly ShiftTotals Totals = new(
        SalesCount: 12, SalesTotal: 1_500_000, DiscountTotal: 20_000, CashSales: 1_000_000, TransferSales: 400_000, CardSales: 100_000,
        VoidCount: 1, VoidTotal: 50_000, VoidCash: 50_000, ReturnCount: 1, CashRefunds: 30_000, TransferRefunds: 0);

    private static ShiftSummaryDto Shift(int id = 7, decimal expected = 1_000_000, ShiftStatus status = ShiftStatus.Open, decimal openingFloat = 500_000) => new(
        id, $"CA261129-{id:0000}", 1, "Thu ngân An", status, status == ShiftStatus.Open ? "Đang mở" : "Đã kết ca",
        new DateTimeOffset(2026, 11, 29, 0, 30, 0, TimeSpan.Zero), status == ShiftStatus.Open ? null : new DateTimeOffset(2026, 11, 29, 9, 0, 0, TimeSpan.Zero),
        openingFloat, Totals, 0, 0, expected,
        status == ShiftStatus.Open ? null : expected, status == ShiftStatus.Open ? null : 0, null, null, null, null, []);

    private static TestHost Host()
    {
        var host = new TestHost(Permissions.ShiftsManage);
        host.CurrentUser.Session = new UserSession(1, "an", "Thu ngân An", "Thu ngân", new HashSet<string>(), DateTimeOffset.UnixEpoch);
        host.SalesOptions = SalesOptions.Default with { StoreUtcOffset = Vn };
        return host;
    }

    // ---- Mở ca -------------------------------------------------------------------------------------

    private sealed class FakeOpenView : RecordingView, IOpenShiftView
    {
        public decimal Float { get; set; }

        public decimal CommitFloat() => Float;
    }

    [Fact]
    public void Open_float_hint_names_what_the_previous_shift_left_or_the_difference()
    {
        using var host = Host();
        var presenter = host.Get<OpenShiftPresenter>().For(500_000, "  Thu ngân An ");

        Assert.Equal("Thu ngân: Thu ngân An", presenter.CashierLine);
        Assert.Equal(("Ca trước để lại két 500.000 ₫", false), presenter.FloatHint(500_000));
        Assert.Equal(("Ca trước để lại 500.000 ₫ – chênh −20.000 ₫", true), presenter.FloatHint(480_000));
        Assert.Equal(("Ca trước không để lại tiền trong két", false), host.Get<OpenShiftPresenter>().For(0, null).FloatHint(100_000));
        Assert.Equal("Thu ngân: —", host.Get<OpenShiftPresenter>().For(0, null).CashierLine);
    }

    [Fact]
    public async Task Open_sends_the_committed_float_and_trimmed_note()
    {
        using var host = Host();
        var opened = Shift();
        host.Shifts.OnOpen = _ => opened;
        var presenter = host.Get<OpenShiftPresenter>().For(500_000, "An");
        var view = new FakeOpenView { Float = 450_000 };
        presenter.Attach(view);
        presenter.SetNote("  thiếu 50k ");

        Assert.Null(await presenter.SaveAsync());

        Assert.Equal(new OpenShiftRequest(450_000, "thiếu 50k"), host.Shifts.Opens.Single());
        Assert.Same(opened, presenter.Opened);
        Assert.Empty(view.Infos);
    }

    [Fact]
    public async Task Open_takes_over_a_shift_opened_on_another_counter()
    {
        using var host = Host();
        var existing = Shift(openingFloat: 300_000);
        host.Shifts.OnOpen = _ => ShiftErrors.AlreadyOpen(existing.Code);
        host.Shifts.Current = new CurrentShiftDto(existing, 0);
        var presenter = host.Get<OpenShiftPresenter>().For(500_000, "An");
        var view = new FakeOpenView { Float = 500_000 };
        presenter.Attach(view);

        Assert.Null(await presenter.SaveAsync());

        Assert.Same(existing, presenter.Opened);
        Assert.Contains("CA261129-0007 lúc 07:30 (tiền đầu ca 300.000 ₫)", Assert.Single(view.Infos));
    }

    [Fact]
    public async Task Open_shows_other_failures_in_the_banner()
    {
        using var host = Host();
        host.Shifts.OnOpen = _ => Error.Validation("Tiền đầu ca không hợp lệ.");
        var presenter = host.Get<OpenShiftPresenter>().For(0, "An");
        presenter.Attach(new FakeOpenView());

        Assert.Equal("Tiền đầu ca không hợp lệ.", await presenter.SaveAsync());
        Assert.Null(presenter.Opened);
        Assert.DoesNotContain("current", host.Shifts.Calls);
    }

    // ---- Thu / chi tiền mặt ------------------------------------------------------------------------

    private sealed class FakeCashView : RecordingView, ICashMovementView
    {
        public decimal Amount { get; set; }
        public List<string> AmountErrors { get; } = new();
        public List<string> ReasonErrors { get; } = new();
        public int Renders { get; private set; }

        public decimal CommitAmount() => Amount;

        public void ShowAmountError(string message) => AmountErrors.Add(message);

        public void ShowReasonError(string message) => ReasonErrors.Add(message);

        public void Render() => Renders++;
    }

    private static (TestHost Host, CashMovementPresenter Presenter, FakeCashView View) CreateCash(CashMovementType type = CashMovementType.PayOut)
    {
        var host = Host();
        var presenter = host.Get<CashMovementPresenter>().For(Shift(expected: 200_000), type);
        var view = new FakeCashView();
        presenter.Attach(view);
        return (host, presenter, view);
    }

    [Fact]
    public void Cash_type_switch_drives_title_tone_and_reasons()
    {
        var (host, presenter, _) = CreateCash(CashMovementType.PayIn);
        using var _h = host;

        Assert.Equal("Thu / chi tiền mặt – ca CA261129-0007", presenter.Title);
        Assert.Equal(0, presenter.TypeIndex);
        Assert.False(presenter.SaveIsDanger);
        Assert.Equal(Tone.Muted, presenter.Preview.Tone);

        presenter.SetTypeIndex(1);
        presenter.SetAmount(250_000);

        Assert.True(presenter.SaveIsDanger);
        Assert.Equal(CashMovementDraft.PayOutReasons, presenter.Draft.QuickReasons);
        Assert.Equal(Tone.Danger, presenter.Preview.Tone); // more than the 200.000 in the drawer
    }

    [Fact]
    public async Task Cash_field_errors_go_to_the_fields_without_calling_the_service()
    {
        var (host, presenter, view) = CreateCash();
        using var _h = host;

        Assert.Equal(string.Empty, await presenter.SaveAsync());
        Assert.Equal("Số tiền phải lớn hơn 0.", Assert.Single(view.AmountErrors));

        view.Amount = 50_000;
        Assert.Equal(string.Empty, await presenter.SaveAsync());
        Assert.Equal("Vui lòng nhập lý do.", Assert.Single(view.ReasonErrors));
        Assert.Empty(host.Shifts.CashMovements);
    }

    [Fact]
    public async Task Cash_saves_the_movement()
    {
        var (host, presenter, view) = CreateCash();
        using var _h = host;
        var updated = Shift(expected: 150_000);
        host.Shifts.OnCashMovement = _ => updated;
        view.Amount = 50_000;
        presenter.SetReason("Mua đá / nước");

        Assert.Null(await presenter.SaveAsync());

        Assert.Equal(new CashMovementRequest(CashMovementType.PayOut, 50_000, "Mua đá / nước"), host.Shifts.CashMovements.Single());
        Assert.Same(updated, presenter.Updated);
    }

    [Fact]
    public async Task Cash_refused_pay_out_refreshes_the_drawer_balance()
    {
        var (host, presenter, view) = CreateCash();
        using var _h = host;
        host.Shifts.OnCashMovement = _ => ShiftErrors.InsufficientCash(120_000);
        host.Shifts.Current = new CurrentShiftDto(Shift(expected: 120_000), 0); // a cash refund meanwhile
        view.Amount = 150_000;
        presenter.SetReason("Chi vặt");

        var message = await presenter.SaveAsync();

        Assert.Equal("Không đủ tiền mặt trong két (hiện có 120.000 ₫).", message);
        Assert.Equal(120_000, presenter.Draft.CashInDrawer);
        Assert.Equal(1, view.Renders);
        Assert.Equal("Trong két chỉ còn 120.000 ₫.", presenter.Draft.AmountError);
        Assert.Null(presenter.Updated);
    }

    [Fact]
    public async Task Cash_on_a_shift_closed_meanwhile_says_so()
    {
        var (host, presenter, view) = CreateCash(CashMovementType.PayIn);
        using var _h = host;
        host.Shifts.OnCashMovement = _ => ShiftErrors.NoOpenShift;
        host.Shifts.Current = new CurrentShiftDto(null, 0);
        view.Amount = 100_000;
        presenter.SetReason("Đổi tiền lẻ");

        Assert.Contains("không còn mở", await presenter.SaveAsync());
        Assert.Equal(0, view.Renders);
    }

    // ---- Kết ca ------------------------------------------------------------------------------------

    private sealed class FakeCloseView : RecordingView, ICloseShiftView
    {
        public int Commits { get; private set; }

        public void CommitInputs() => Commits++;
    }

    private static (TestHost Host, CloseShiftPresenter Presenter, FakeCloseView View) CreateClose(bool forOther = false)
    {
        var host = Host();
        var shift = Shift(expected: 1_000_000);
        host.Shifts.Summaries[shift.ShiftId] = shift;
        var presenter = host.Get<CloseShiftPresenter>().For(shift, host.SalesOptions, forOther);
        var view = new FakeCloseView();
        presenter.Attach(view);
        return (host, presenter, view);
    }

    [Fact]
    public void Close_texts_follow_the_sheet()
    {
        var (host, presenter, _) = CreateClose(forOther: true);
        using var _h = host;

        Assert.Equal("Kết ca hộ – CA261129-0007 (Thu ngân An)", presenter.Title);
        Assert.Equal("Kết ca hộ", presenter.SaveText);
        Assert.StartsWith("Thu ngân: Thu ngân An  ·  Mở ca: 29/11/2026 07:30  ·  12 HĐ", presenter.HeaderLine);

        presenter.Sheet.SetCount(500_000, 2);
        Assert.Equal(Tone.Success, presenter.VarianceTone);
        Assert.Equal("2", presenter.NoteCountText);

        presenter.Sheet.SetCount(2_000, 1);
        Assert.Equal("+2.000 ₫", presenter.VarianceAmountText);
        Assert.Equal(Tone.Warning, presenter.VarianceTone);

        presenter.Sheet.SetCount(500_000, 1);
        Assert.Equal(Tone.Danger, presenter.VarianceTone);
        Assert.Contains("thiếu tiền 498.000 ₫", presenter.ConfirmMessage);
    }

    [Fact]
    public async Task Close_confirms_then_sends_the_expected_cash_it_showed()
    {
        var (host, presenter, view) = CreateClose();
        using var _h = host;
        var closed = Shift(status: ShiftStatus.Closed);
        host.Shifts.OnClose = _ => closed;
        presenter.Sheet.SetCount(500_000, 2);
        presenter.Sheet.SetCashLeftInDrawer(500_000);

        Assert.Null(await presenter.SaveAsync());

        Assert.Equal(1, view.Commits);
        Assert.Contains("Bàn giao 500.000 ₫, để lại két 500.000 ₫", Assert.Single(view.Questions));
        var request = host.Shifts.Closes.Single();
        Assert.Equal(1_000_000, request.ExpectedCash);
        Assert.Same(closed, presenter.ClosedShift);
        Assert.False(presenter.ClosedElsewhere);
    }

    [Fact]
    public async Task Close_declined_or_blocked_does_not_close()
    {
        var (host, presenter, view) = CreateClose();
        using var _h = host;

        Assert.Equal("Vui lòng đếm tiền mặt trong két.", await presenter.SaveAsync());
        Assert.Empty(view.Questions);

        presenter.Sheet.SetMode(CashCountMode.TypedTotal);
        presenter.Sheet.SetTypedTotal(1_000_000);
        view.ConfirmAnswer = false;
        Assert.Equal(string.Empty, await presenter.SaveAsync());
        Assert.Empty(host.Shifts.Closes);
        Assert.Null(presenter.ClosedShift);
    }

    [Fact]
    public async Task Close_after_a_sale_during_counting_refreshes_the_sheet_and_asks_to_review()
    {
        var (host, presenter, view) = CreateClose();
        using var _h = host;
        presenter.Sheet.SetCount(500_000, 2); // matched 1.000.000 when counted
        host.Shifts.Summaries[7] = Shift(expected: 1_035_000); // a 35.000 cash sale meanwhile

        var message = await presenter.SaveAsync();

        Assert.Contains("từ 1.000.000 ₫ thành 1.035.000 ₫", message);
        Assert.Empty(view.Questions);
        Assert.Empty(host.Shifts.Closes);
        Assert.Equal(1_035_000, presenter.Sheet.Expected);
        Assert.Equal(1_000_000, presenter.Sheet.Counted); // counts kept
        Assert.Equal(-35_000, presenter.Sheet.Variance);
        Assert.Contains("ghi chú", presenter.Sheet.Blocker);
    }

    [Fact]
    public async Task Close_refused_by_a_last_second_sale_refreshes_the_sheet()
    {
        var (host, presenter, view) = CreateClose();
        using var _h = host;
        presenter.Sheet.SetCount(500_000, 2);
        host.Shifts.OnClose = r =>
        {
            host.Shifts.Summaries[7] = Shift(expected: 1_002_000);
            return ShiftErrors.ExpectedCashChanged(r.ExpectedCash!.Value, 1_002_000);
        };

        var message = await presenter.SaveAsync();

        Assert.Contains("thành 1.002.000 ₫", message);
        Assert.Equal(1_002_000, presenter.Sheet.Expected);
        Assert.Null(presenter.ClosedShift);
    }

    [Fact]
    public async Task Close_of_a_shift_closed_elsewhere_reports_it_and_returns_that_report()
    {
        var (host, presenter, view) = CreateClose(forOther: true);
        using var _h = host;
        presenter.Sheet.SetMode(CashCountMode.TypedTotal);
        presenter.Sheet.SetTypedTotal(1_000_000);
        var closed = Shift(status: ShiftStatus.Closed);
        host.Shifts.Summaries[7] = closed;

        Assert.Null(await presenter.SaveAsync());

        Assert.Contains("đã được kết trên máy khác", Assert.Single(view.Infos));
        Assert.Empty(view.Questions);
        Assert.Empty(host.Shifts.Closes);
        Assert.Same(closed, presenter.ClosedShift);
        Assert.True(presenter.ClosedElsewhere);
    }

    [Fact]
    public async Task Close_failed_reload_shows_the_error()
    {
        var (host, presenter, _) = CreateClose();
        using var _h = host;
        presenter.Sheet.SetMode(CashCountMode.TypedTotal);
        presenter.Sheet.SetTypedTotal(1_000_000);
        host.Shifts.Summaries.Clear();

        Assert.Equal("Không tìm thấy ca làm việc.", await presenter.SaveAsync());
        Assert.Empty(host.Shifts.Closes);
    }
}
