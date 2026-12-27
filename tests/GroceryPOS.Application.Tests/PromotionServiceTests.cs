using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Promotions;
using GroceryPOS.Application.Tests.Fakes;
using GroceryPOS.Application.Validation;
using GroceryPOS.Domain.Auditing;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Promotions;

namespace GroceryPOS.Application.Tests;

internal sealed class InMemoryPromotionRepository : InMemoryRepository<Promotion>, IPromotionRepository
{
    public Task<IReadOnlyList<string>> ListCodesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>(Items.Select(p => p.Code).ToList());

    public Task<IReadOnlyList<Promotion>> ListOnDateAsync(DateOnly date, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Promotion>>(Items.Where(p => !p.IsStopped && p.Schedule.IncludesDate(date)).ToList());
}

public class PromotionServiceTests
{
    private static readonly DateOnly Today = new(2026, 12, 28);

    private readonly InMemoryPromotionRepository _promotions = new();
    private readonly InMemoryProductRepository _products = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly UserSessionStore _session = new();
    private readonly RecordingAuditService _audit = new();
    private readonly FakeClock _clock = new() { Now = new DateTimeOffset(2026, 12, 28, 3, 0, 0, TimeSpan.Zero) }; // 10:00 in Vietnam
    private readonly Product _milk;
    private readonly Product _noodles;
    private readonly Product _eggs;

    public PromotionServiceTests()
    {
        _milk = new Product("SUA01", "Sữa TH 1L", 1, "hộp", 26_000, 32_000);
        _noodles = new Product("MI01", "Mì Hảo Hảo", 1, "gói", 3_200, 4_000);
        _eggs = new Product("TRUNG", "Trứng gà", 1, "quả", 2_800, 3_500);
        _products.Add(_milk);
        _products.Add(_noodles);
        _products.Add(_eggs);
        SignIn(Permissions.ProductsView, Permissions.PromotionsManage, Permissions.SalesCreate);
    }

    private PromotionService CreateSut() => new(_promotions, _products, _uow, _session, _audit, _clock);

    private void SignIn(params string[] permissions) =>
        _session.SignIn(new UserSession(1, "quanly", "Quản lý", SystemRoles.Manager, permissions.ToHashSet(), _clock.Now));

    private SavePromotionRequest MilkWeek(decimal price = 28_000, int days = 6) =>
        new("Tuần lễ sữa", PromotionType.SpecialPrice, Today, Today.AddDays(days),
            [new PromotionItemInput(_milk.Id, PromotionItemRole.Discounted, 1, price)]);

    private SavePromotionRequest NoodleCombo(decimal price = 6_000) =>
        new("Combo sáng", PromotionType.ComboPrice, Today, Today.AddDays(6),
            [new PromotionItemInput(_noodles.Id, PromotionItemRole.ComboPart, 1), new PromotionItemInput(_eggs.Id, PromotionItemRole.ComboPart, 1)],
            ComboPrice: price);

    [Fact]
    public async Task Create_numbers_the_promotion_audits_and_saves()
    {
        var first = await CreateSut().CreateAsync(MilkWeek());
        var second = await CreateSut().CreateAsync(NoodleCombo());

        Assert.True(first.IsSuccess, first.IsFailure ? first.Error.Message : null);
        Assert.Equal(("KM0001", PromotionStatus.Running), (first.Value.Code, first.Value.Status));
        Assert.Equal("KM0002", second.Value.Code);
        Assert.Equal("Sữa TH 1L 28.000 ₫", first.Value.Summary);
        Assert.Equal("1 Mì Hảo Hảo + 1 Trứng gà = 6.000 ₫", second.Value.Summary);
        Assert.Equal("Đang chạy", first.Value.StatusName);
        Assert.Equal(2, _uow.SaveCount);
        var entry = _audit.Entries[0];
        Assert.Equal(AuditActions.PromotionCreated, entry.Action);
        Assert.Contains("SUA01 28.000 ₫", entry.Details);
    }

    [Fact]
    public async Task Promotional_price_must_be_below_the_current_selling_price()
    {
        var result = await CreateSut().CreateAsync(MilkWeek(price: 32_000));

        Assert.Equal("validation", result.Error.Code);
        Assert.Contains("phải thấp hơn giá bán hiện tại (32.000 ₫/hộp)", result.Error.Message);
        Assert.Empty(_promotions.All);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task Combo_must_cost_less_than_its_parts()
    {
        var result = await CreateSut().CreateAsync(NoodleCombo(price: 7_500));
        Assert.Contains("phải thấp hơn tổng giá mua lẻ (7.500 ₫)", result.Error.Message);
    }

    [Fact]
    public async Task Products_must_exist_and_be_on_sale()
    {
        var missing = MilkWeek() with { Items = [new PromotionItemInput(99, PromotionItemRole.Discounted, 1, 1_000)] };
        Assert.Contains("#99", (await CreateSut().CreateAsync(missing)).Error.Message);

        _milk.Deactivate();
        Assert.Contains("ngừng kinh doanh", (await CreateSut().CreateAsync(MilkWeek())).Error.Message);
    }

    [Fact]
    public async Task A_promotion_that_already_ended_cannot_be_created()
    {
        var past = MilkWeek() with { StartDate = Today.AddDays(-10), EndDate = Today.AddDays(-1) };
        Assert.Equal(PromotionErrors.AlreadyEnded, (await CreateSut().CreateAsync(past)).Error);

        // Starting in the past but still running today is fine.
        var running = MilkWeek() with { StartDate = Today.AddDays(-3), EndDate = Today };
        Assert.True((await CreateSut().CreateAsync(running)).IsSuccess);
    }

    [Fact]
    public async Task Writes_need_promotions_manage_and_reading_needs_products_view()
    {
        SignIn(Permissions.ProductsView);
        Assert.Equal(PromotionErrors.Denied, (await CreateSut().CreateAsync(MilkWeek())).Error);
        Assert.Equal(PromotionErrors.Denied, (await CreateSut().StopAsync(1)).Error);
        Assert.True((await CreateSut().ListAsync()).IsSuccess);
        Assert.Equal("forbidden", (await CreateSut().ListForTodayAsync()).Error.Code);

        SignIn(Permissions.SalesCreate);
        Assert.Equal("forbidden", (await CreateSut().ListAsync()).Error.Code);

        _session.SignOut();
        Assert.Equal("auth.required", (await CreateSut().ListAsync()).Error.Code);
    }

    [Fact]
    public async Task Update_changes_a_running_promotion_and_audits_before_and_after()
    {
        var created = await CreateSut().CreateAsync(MilkWeek());

        var updated = await CreateSut().UpdateAsync(created.Value.Id, MilkWeek(price: 27_000, days: 13) with { Name = "Sữa giá sốc" });

        Assert.True(updated.IsSuccess);
        Assert.Equal(("KM0001", "Sữa giá sốc", Today.AddDays(13)), (updated.Value.Code, updated.Value.Name, updated.Value.EndDate));
        var details = _audit.Entries.Last().Details!;
        Assert.Equal(AuditActions.PromotionUpdated, _audit.Entries.Last().Action);
        Assert.Contains("SUA01 28.000 ₫ → Sữa giá sốc", details);
        Assert.EndsWith("SUA01 27.000 ₫", details);
    }

    [Fact]
    public async Task Update_cannot_change_the_type_or_touch_a_stopped_promotion()
    {
        var created = await CreateSut().CreateAsync(MilkWeek());
        Assert.Equal(PromotionErrors.TypeChanged, (await CreateSut().UpdateAsync(created.Value.Id, NoodleCombo())).Error);

        await CreateSut().StopAsync(created.Value.Id);
        var result = await CreateSut().UpdateAsync(created.Value.Id, MilkWeek(price: 27_000));
        Assert.Equal("conflict", result.Error.Code);
        Assert.Equal(28_000m, _promotions.All.Single().Items.Single().Price);
        Assert.Equal("not_found", (await CreateSut().UpdateAsync(42, MilkWeek())).Error.Code);
    }

    [Fact]
    public async Task Stop_ends_the_promotion_now_and_a_second_stop_is_a_conflict()
    {
        var created = await CreateSut().CreateAsync(MilkWeek());

        var stopped = await CreateSut().StopAsync(created.Value.Id);

        Assert.Equal((PromotionStatus.Stopped, "quanly"), (stopped.Value.Status, stopped.Value.StoppedBy));
        Assert.Equal(_clock.Now, stopped.Value.StoppedAt);
        Assert.Equal(AuditActions.PromotionStopped, _audit.Entries.Last().Action);

        // Another counter pressed "Dừng" on a list read before the stop.
        var again = await CreateSut().StopAsync(created.Value.Id);
        Assert.Equal("conflict", again.Error.Code);
        Assert.Single(_audit.Entries, e => e.Action == AuditActions.PromotionStopped);
    }

    [Fact]
    public async Task Stopping_an_upcoming_promotion_cancels_it()
    {
        var created = await CreateSut().CreateAsync(MilkWeek() with { StartDate = Today.AddDays(3), EndDate = Today.AddDays(5) });
        Assert.Equal(PromotionStatus.Upcoming, created.Value.Status);

        await CreateSut().StopAsync(created.Value.Id);
        Assert.EndsWith("hủy trước khi bắt đầu", _audit.Entries.Last().Details);
    }

    [Fact]
    public async Task List_puts_running_first_then_upcoming_then_finished()
    {
        var upcoming = await CreateSut().CreateAsync(MilkWeek() with { StartDate = Today.AddDays(3), EndDate = Today.AddDays(5) });
        var stopped = await CreateSut().CreateAsync(NoodleCombo());
        await CreateSut().StopAsync(stopped.Value.Id);
        var running = await CreateSut().CreateAsync(MilkWeek());

        var list = (await CreateSut().ListAsync()).Value;

        Assert.Equal([running.Value.Id, upcoming.Value.Id, stopped.Value.Id], list.Select(p => p.Id));
        Assert.Equal(["Đang chạy", "Sắp diễn ra", "Đã dừng"], list.Select(p => p.StatusName));
    }

    [Fact]
    public async Task Status_turns_ended_after_the_last_store_day()
    {
        var created = await CreateSut().CreateAsync(MilkWeek(days: 0));
        _clock.Now = new DateTimeOffset(2026, 12, 28, 16, 59, 0, TimeSpan.Zero); // 23:59 store time
        Assert.Equal(PromotionStatus.Running, (await CreateSut().GetAsync(created.Value.Id)).Value.Promotion.Status);
        _clock.Now = new DateTimeOffset(2026, 12, 28, 17, 0, 0, TimeSpan.Zero); // midnight store time
        Assert.Equal(PromotionStatus.Ended, (await CreateSut().GetAsync(created.Value.Id)).Value.Promotion.Status);
        Assert.Equal("conflict", (await CreateSut().StopAsync(created.Value.Id)).Error.Code);
    }

    [Fact]
    public async Task Detail_shows_current_prices_and_flags_a_price_at_or_below_cost()
    {
        var created = await CreateSut().CreateAsync(MilkWeek(price: 26_000));
        var combo = await CreateSut().CreateAsync(NoodleCombo());

        var detail = (await CreateSut().GetAsync(created.Value.Id)).Value;
        var item = Assert.Single(detail.Items);
        Assert.Equal(("SUA01", 32_000m, true), (item.ProductCode, item.RegularPrice, item.BelowCost));
        Assert.Equal(7_500m, (await CreateSut().GetAsync(combo.Value.Id)).Value.RegularComboValue);
    }

    [Fact]
    public async Task Rules_for_today_leave_out_stopped_upcoming_and_ended_promotions()
    {
        var running = await CreateSut().CreateAsync(MilkWeek());
        await CreateSut().CreateAsync(MilkWeek() with { StartDate = Today.AddDays(1), EndDate = Today.AddDays(2) });
        var stopped = await CreateSut().CreateAsync(NoodleCombo());
        await CreateSut().StopAsync(stopped.Value.Id);

        var rules = (await CreateSut().ListForTodayAsync()).Value;

        Assert.Equal(running.Value.Id, Assert.Single(rules).PromotionId);
        Assert.Equal(28_000m, rules[0].Items.Single().Price);
    }

    [Fact]
    public void Validator_reports_field_errors_for_the_dialog()
    {
        var validator = new SavePromotionRequestValidator();
        var bad = new SavePromotionRequest("", PromotionType.SpecialPrice, Today, Today.AddDays(-1),
            [new PromotionItemInput(0, PromotionItemRole.Discounted, 1, null)], StartTime: new TimeOnly(10, 0));

        var errors = validator.Validate(bad).ToFieldErrors();

        Assert.Contains("Name", errors.Keys);
        Assert.Contains("EndDate", errors.Keys);
        Assert.Contains("EndTime", errors.Keys);
        Assert.Contains("Items[0].ProductId", errors.Keys);
        Assert.Contains("Items[0].Price", errors.Keys);

        var badCombo = NoodleCombo() with { ComboPrice = null, Items = [new PromotionItemInput(1, PromotionItemRole.ComboPart, 1)] };
        var comboErrors = validator.Validate(badCombo).ToFieldErrors();
        Assert.Contains("ComboPrice", comboErrors.Keys);
        Assert.Contains("Items", comboErrors.Keys);
        Assert.True(validator.Validate(MilkWeek()).IsValid);
    }
}
