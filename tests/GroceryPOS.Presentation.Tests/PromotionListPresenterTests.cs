using GroceryPOS.Application.Common;
using GroceryPOS.Application.Promotions;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Promotions;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Promotions;

namespace GroceryPOS.Presentation.Tests;

public sealed class PromotionListPresenterTests
{
    // The test clock: Friday 20/11/2026 10:00 (+07:00).
    private static readonly DateOnly Today = new(2026, 11, 20);

    private sealed class FakeListView : RecordingView, IPromotionListView
    {
        public PromotionType? TypeAnswer { get; set; } = PromotionType.SpecialPrice;
        public bool EditorResult { get; set; } = true;
        public List<PromotionEditorRequest> Opened { get; } = new();
        public int TypeQuestions { get; private set; }
        public int Reloads { get; private set; }
        public string? Counts { get; private set; }

        public PromotionType? ChooseType()
        {
            TypeQuestions++;
            return TypeAnswer;
        }

        public bool OpenEditor(PromotionEditorRequest request)
        {
            Opened.Add(request);
            return EditorResult;
        }

        public Task ReloadAsync()
        {
            Reloads++;
            return Task.CompletedTask;
        }

        public void ShowCounts(string text) => Counts = text;
    }

    internal static PromotionDto Dto(
        int id,
        PromotionStatus status,
        DateOnly? start = null,
        DateOnly? end = null,
        PromotionDays days = PromotionDays.Every,
        TimeOnly? from = null,
        TimeOnly? to = null,
        PromotionType type = PromotionType.SpecialPrice,
        string? stoppedBy = null) =>
        new(id, $"KM{id:0000}", $"Chương trình {id}", type, start ?? Today, end ?? Today.AddDays(6), days, from, to, status, 1, "Sữa TH 28.000 ₫",
            status == PromotionStatus.Stopped ? new DateTimeOffset(2026, 11, 19, 15, 0, 0, TimeSpan.FromHours(7)) : null, stoppedBy);

    private static (TestHost Host, PromotionListPresenter Presenter, FakeListView View) Create(bool canManage = true)
    {
        var host = canManage ? new TestHost(Permissions.ProductsView, Permissions.PromotionsManage) : new TestHost(Permissions.ProductsView);
        var presenter = host.Get<PromotionListPresenter>();
        var view = new FakeListView();
        presenter.Attach(view);
        return (host, presenter, view);
    }

    [Fact]
    public void Can_manage_follows_the_promotions_manage_permission()
    {
        using var allowed = new TestHost(Permissions.PromotionsManage);
        using var denied = new TestHost(Permissions.ProductsView);
        Assert.True(allowed.Get<PromotionListPresenter>().CanManage);
        Assert.False(denied.Get<PromotionListPresenter>().CanManage);
    }

    [Fact]
    public async Task Status_text_follows_dates_weekdays_and_hours_at_the_store_clock()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        host.Promotions.Items.AddRange(new[]
        {
            Dto(1, PromotionStatus.Running),
            Dto(2, PromotionStatus.Running, from: new TimeOnly(17, 0), to: new TimeOnly(19, 0)),
            Dto(3, PromotionStatus.Running, days: PromotionDays.Saturday | PromotionDays.Sunday),
            Dto(4, PromotionStatus.Running, from: new TimeOnly(9, 0), to: new TimeOnly(11, 0), days: PromotionDays.Friday),
            Dto(5, PromotionStatus.Upcoming, start: Today.AddDays(1)),
            Dto(6, PromotionStatus.Upcoming, start: Today.AddDays(5)),
            Dto(7, PromotionStatus.Ended, start: Today.AddDays(-10), end: Today.AddDays(-1)),
            Dto(8, PromotionStatus.Stopped, stoppedBy: "quanly"),
        });

        var rows = (await presenter.LoadAsync())!;

        Assert.Equal(
            new[]
            {
                "Đang chạy", "Đang chạy · ngoài khung giờ", "Đang chạy · nghỉ hôm nay", "Đang chạy",
                "Sắp diễn ra · từ ngày mai", "Sắp diễn ra · còn 5 ngày", "Đã hết", "Đã dừng · quanly",
            },
            rows.Select(r => r.StatusText));
        Assert.Equal(new[] { true, false, false, true, false, false, false, false }, rows.Select(r => r.AppliesNow));
        Assert.Equal(new[] { Tone.Success, Tone.Normal, Tone.Normal, Tone.Success, Tone.Info, Tone.Info, Tone.Muted, Tone.Muted }, rows.Select(r => r.StatusTone));
        Assert.Equal("4 đang chạy (2 đang áp dụng lúc này) · 2 sắp diễn ra · 2 đã hết hoặc đã dừng", view.Counts);
    }

    [Fact]
    public async Task Status_uses_the_store_offset_not_utc()
    {
        var (host, presenter, _) = Create();
        using var __ = host;
        // 18:30 store time is 11:30 UTC: a 17:00–19:00 promotion applies.
        host.Clock.Now = new DateTimeOffset(2026, 11, 20, 11, 30, 0, TimeSpan.Zero);
        host.Promotions.Items.Add(Dto(1, PromotionStatus.Running, from: new TimeOnly(17, 0), to: new TimeOnly(19, 0)));

        var row = Assert.Single((await presenter.LoadAsync())!);

        Assert.True(row.AppliesNow);
        Assert.Equal("Đang chạy", row.StatusText);
    }

    [Fact]
    public async Task Stopped_without_a_user_name_says_only_da_dung()
    {
        var (host, presenter, _) = Create();
        using var __ = host;
        host.Promotions.Items.Add(Dto(1, PromotionStatus.Stopped));

        Assert.Equal("Đã dừng", Assert.Single((await presenter.LoadAsync())!).StatusText);
    }

    [Fact]
    public void Counts_of_an_empty_list_invite_to_create_one()
    {
        Assert.StartsWith("Chưa có chương trình khuyến mãi nào", PromotionListPresenter.CountsText([]));
        Assert.Equal(
            "1 đang chạy · 0 sắp diễn ra · 0 đã hết hoặc đã dừng",
            PromotionListPresenter.CountsText([PromotionRow.From(Dto(1, PromotionStatus.Running), new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.FromHours(7)), TimeSpan.FromHours(7))]));
    }

    [Theory]
    [InlineData(PromotionFilter.All, new[] { 1, 2, 3, 4 })]
    [InlineData(PromotionFilter.Running, new[] { 1 })]
    [InlineData(PromotionFilter.Upcoming, new[] { 2 })]
    [InlineData(PromotionFilter.Finished, new[] { 3, 4 })]
    public async Task Filter_keeps_the_matching_rows(PromotionFilter filter, int[] expected)
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        host.Promotions.Items.AddRange(new[]
        {
            Dto(1, PromotionStatus.Running), Dto(2, PromotionStatus.Upcoming, start: Today.AddDays(2)),
            Dto(3, PromotionStatus.Ended, Today.AddDays(-9), Today.AddDays(-2)), Dto(4, PromotionStatus.Stopped),
        });
        presenter.Filter = filter;

        var rows = (await presenter.LoadAsync())!;

        Assert.Equal(expected, rows.Select(r => r.Id));
        Assert.Equal(expected, presenter.Filtered().Select(r => r.Id));
        Assert.Contains("1 đang chạy", view.Counts); // the counts always cover every promotion
    }

    [Fact]
    public async Task Failed_load_toasts_and_returns_null()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        host.Promotions.FailWith = Error.Forbidden();

        Assert.Null(await presenter.LoadAsync());
        Assert.Equal(new[] { Error.Forbidden().Message }, view.Errors);
        Assert.Null(view.Counts);
    }

    [Fact]
    public async Task Add_without_permission_warns_and_asks_nothing()
    {
        var (host, presenter, view) = Create(canManage: false);
        using var _ = host;

        await presenter.AddAsync();

        Assert.Equal(new[] { "Bạn không có quyền quản lý khuyến mãi." }, view.Warnings);
        Assert.Equal(0, view.TypeQuestions);
        Assert.Empty(view.Opened);
    }

    [Fact]
    public async Task Add_asks_the_type_then_opens_a_new_promotion_of_that_type()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        view.TypeAnswer = PromotionType.ComboPrice;

        await presenter.AddAsync();

        var request = Assert.Single(view.Opened);
        Assert.Equal(PromotionType.ComboPrice, request.Type);
        Assert.Null(request.Detail);
        Assert.False(request.Copy);
        Assert.Equal(new[] { "Đã tạo chương trình giá combo." }, view.Successes);
        Assert.Equal(1, view.Reloads);
    }

    [Fact]
    public async Task Add_backed_out_of_the_type_question_opens_nothing()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        view.TypeAnswer = null;

        await presenter.AddAsync();

        Assert.Empty(view.Opened);
        Assert.Equal(0, view.Reloads);
    }

    [Fact]
    public async Task Cancelled_editor_neither_toasts_nor_reloads()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        view.EditorResult = false;

        await presenter.AddAsync();

        Assert.Empty(view.Successes);
        Assert.Equal(0, view.Reloads);
    }

    [Fact]
    public async Task Open_loads_the_detail_and_opens_it_for_editing()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        var dto = Dto(3, PromotionStatus.Running, type: PromotionType.BuyXGetY);
        host.Promotions.Items.Add(dto);
        host.Promotions.Details[3] = new PromotionDetailDto(dto, [], null, null);
        var row = Assert.Single((await presenter.LoadAsync())!);

        await presenter.OpenAsync(row);

        var request = Assert.Single(view.Opened);
        Assert.Equal(PromotionType.BuyXGetY, request.Type);
        Assert.Same(host.Promotions.Details[3], request.Detail);
        Assert.False(request.Copy);
        Assert.Equal(new[] { "Đã lưu khuyến mãi KM0003." }, view.Successes);
    }

    [Fact]
    public async Task Open_of_a_promotion_deleted_elsewhere_warns_and_reloads()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        host.Promotions.Items.Add(Dto(3, PromotionStatus.Running));
        host.Promotions.GetFailsWith = PromotionErrors.NotFound(3);
        var row = Assert.Single((await presenter.LoadAsync())!);

        await presenter.OpenAsync(row);

        Assert.Empty(view.Opened);
        Assert.Equal(new[] { PromotionErrors.NotFound(3).Message }, view.Warnings);
        Assert.Equal(1, view.Reloads);
    }

    [Fact]
    public async Task Copy_opens_a_new_promotion_prefilled_from_the_old_one()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        var dto = Dto(7, PromotionStatus.Ended, Today.AddDays(-10), Today.AddDays(-1));
        host.Promotions.Items.Add(dto);
        host.Promotions.Details[7] = new PromotionDetailDto(dto, [], null, null);
        var row = Assert.Single((await presenter.LoadAsync())!);

        await presenter.CopyAsync(row);

        var request = Assert.Single(view.Opened);
        Assert.True(request.Copy);
        Assert.Same(host.Promotions.Details[7], request.Detail);
        Assert.Equal(new[] { "Đã tạo chương trình mới từ KM0007." }, view.Successes);
    }

    [Fact]
    public async Task Copy_without_permission_warns()
    {
        var (host, presenter, view) = Create(canManage: false);
        using var _ = host;

        await presenter.CopyAsync(PromotionRow.From(Dto(7, PromotionStatus.Ended), DateTimeOffset.UtcNow, TimeSpan.FromHours(7)));

        Assert.Single(view.Warnings);
        Assert.DoesNotContain(host.Promotions.Calls, c => c.StartsWith("get", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Stopping_a_running_promotion_asks_in_red_then_stops_and_reloads()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        host.Promotions.Items.Add(Dto(2, PromotionStatus.Running));
        var row = Assert.Single((await presenter.LoadAsync())!);

        await presenter.StopAsync(row);

        var question = Assert.Single(view.DangerQuestions);
        Assert.Contains("Dừng ngay khuyến mãi KM0002", question);
        Assert.Contains("hóa đơn đã bán vẫn giữ giá khuyến mãi", question);
        Assert.Contains("stop:2", host.Promotions.Calls);
        Assert.Equal(new[] { "Đã dừng khuyến mãi KM0002." }, view.Successes);
        Assert.Equal(1, view.Reloads);
    }

    [Fact]
    public async Task Stopping_an_upcoming_promotion_cancels_it()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        host.Promotions.Items.Add(Dto(4, PromotionStatus.Upcoming, start: Today.AddDays(3)));
        var row = Assert.Single((await presenter.LoadAsync())!);

        Assert.Equal("Hủy chương trình", PromotionListPresenter.StopText(row));
        await presenter.StopAsync(row);

        Assert.Contains("Hủy chương trình KM0004", Assert.Single(view.Questions));
        Assert.Equal(new[] { "Đã hủy chương trình KM0004." }, view.Successes);
    }

    [Fact]
    public async Task Declined_stop_changes_nothing()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        host.Promotions.Items.Add(Dto(2, PromotionStatus.Running));
        var row = Assert.Single((await presenter.LoadAsync())!);
        view.ConfirmAnswer = false;

        await presenter.StopAsync(row);

        Assert.DoesNotContain("stop:2", host.Promotions.Calls);
        Assert.Equal(0, view.Reloads);
    }

    [Theory]
    [InlineData(PromotionStatus.Ended, "đã kết thúc")]
    [InlineData(PromotionStatus.Stopped, "đã dừng")]
    public async Task Finished_promotions_cannot_be_stopped(PromotionStatus status, string expected)
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        var row = PromotionRow.From(Dto(5, status), host.Clock.GetUtcNow(), TimeSpan.FromHours(7));

        Assert.False(row.CanStop);
        await presenter.StopAsync(row);

        Assert.Contains(expected, Assert.Single(view.Warnings));
        Assert.Empty(view.Questions);
        Assert.DoesNotContain("stop:5", host.Promotions.Calls);
    }

    [Fact]
    public async Task Failed_stop_warns_and_reloads_to_show_what_changed()
    {
        var (host, presenter, view) = Create();
        using var _ = host;
        host.Promotions.Items.Add(Dto(2, PromotionStatus.Running));
        host.Promotions.StopFailsWith = Error.Conflict("Khuyến mãi KM0002 đã dừng.");
        var row = Assert.Single((await presenter.LoadAsync())!);

        await presenter.StopAsync(row);

        Assert.Equal(new[] { "Khuyến mãi KM0002 đã dừng." }, view.Warnings);
        Assert.Empty(view.Successes);
        Assert.Equal(1, view.Reloads);
    }

    [Fact]
    public async Task Stop_without_permission_warns()
    {
        var (host, presenter, view) = Create(canManage: false);
        using var _ = host;

        await presenter.StopAsync(PromotionRow.From(Dto(2, PromotionStatus.Running), host.Clock.GetUtcNow(), TimeSpan.FromHours(7)));

        Assert.Equal(new[] { "Bạn không có quyền quản lý khuyến mãi." }, view.Warnings);
        Assert.Empty(host.Promotions.Calls);
    }

    [Fact]
    public void Open_button_says_xem_for_stopped_promotions_and_readers()
    {
        using var managerHost = new TestHost(Permissions.PromotionsManage);
        using var readerHost = new TestHost(Permissions.ProductsView);
        var manager = managerHost.Get<PromotionListPresenter>();
        var reader = readerHost.Get<PromotionListPresenter>();
        var now = managerHost.Clock.GetUtcNow();
        var running = PromotionRow.From(Dto(1, PromotionStatus.Running), now, TimeSpan.FromHours(7));
        var stopped = PromotionRow.From(Dto(2, PromotionStatus.Stopped), now, TimeSpan.FromHours(7));

        Assert.Equal("Sửa", manager.OpenText(running));
        Assert.Equal("Xem", manager.OpenText(stopped));
        Assert.Equal("Xem", reader.OpenText(running));
        Assert.Equal("Dừng khuyến mãi", PromotionListPresenter.StopText(running));
    }
}
