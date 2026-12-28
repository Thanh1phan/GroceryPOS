using GroceryPOS.Application.Catalog;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Promotions;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Promotions;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Promotions;

namespace GroceryPOS.Presentation.Tests;

public sealed class PromotionEditPresenterTests
{
    // The test clock: Friday 20/11/2026 10:00 (+07:00).
    private static readonly DateOnly Today = new(2026, 11, 20);

    private static readonly ProductListItem Milk = Product(1, "Sữa TH 1L", cost: 26_000, sell: 32_000);
    private static readonly ProductListItem Coke = Product(2, "Coca lon", cost: 7_000, sell: 10_000, unit: "lon");
    private static readonly ProductListItem Noodle = Product(3, "Mì Hảo Hảo", cost: 3_000, sell: 3_500, unit: "gói");
    private static readonly ProductListItem Egg = Product(4, "Trứng gà", cost: 2_500, sell: 3_000, unit: "quả");
    private static readonly ProductListItem Old = Product(5, "Bánh ngừng bán", cost: 5_000, sell: 8_000, active: false);

    private sealed class FakeEditView : RecordingView, IPromotionEditView
    {
        public string PromotionName { get; set; } = "Giờ vàng";
        public DateOnly? StartDate { get; set; } = Today;
        public DateOnly? EndDate { get; set; } = Today.AddDays(6);
        public PromotionDays Days { get; set; } = PromotionDays.Every;
        public bool UseTimeWindow { get; set; }
        public string StartTimeText { get; set; } = string.Empty;
        public string EndTimeText { get; set; } = string.Empty;
        public decimal? ComboPrice { get; set; }
        public string Note { get; set; } = "  ";
        public List<int?> Rendered { get; } = new();
        public (string Text, Tone Tone)? Summary { get; private set; }
        public List<PromotionField> Focused { get; } = new();
        public Queue<ProductListItem?> Picks { get; } = new();
        public List<(int Count, string Title)> PickerCalls { get; } = new();

        public void RenderLines(int? select = null) => Rendered.Add(select);

        public void RenderSummary(string text, Tone tone) => Summary = (text, tone);

        public void FocusField(PromotionField field) => Focused.Add(field);

        public ProductListItem? PickProduct(IReadOnlyList<ProductListItem> catalog, string title)
        {
            PickerCalls.Add((catalog.Count, title));
            return Picks.Count > 0 ? Picks.Dequeue() : null;
        }
    }

    private static ProductListItem Product(int id, string name, decimal cost, decimal sell, string unit = "hộp", bool active = true) =>
        new(id, $"SP{id:000}", $"89300000000{id}", name, 1, "Tạp hóa", unit, cost, sell, 0, 10, 2, active);

    private static (TestHost Host, PromotionEditPresenter Presenter, FakeEditView View) Create(
        PromotionEditorRequest request, bool canManage = true)
    {
        var host = canManage ? new TestHost(Permissions.ProductsView, Permissions.PromotionsManage) : new TestHost(Permissions.ProductsView);
        host.Products.Items.AddRange(new[] { Milk, Coke, Noodle, Egg, Old });
        var presenter = host.Get<PromotionEditPresenter>().For(request);
        var view = new FakeEditView();
        presenter.Attach(view);
        return (host, presenter, view);
    }

    private static (TestHost Host, PromotionEditPresenter Presenter, FakeEditView View) Create(PromotionType type, bool canManage = true) =>
        Create(new PromotionEditorRequest(type), canManage);

    private static PromotionItemDto Item(ProductListItem p, PromotionItemRole role, int quantity = 1, decimal? price = null) =>
        new(p.Id, p.Code, p.Name, p.Unit, role, quantity, price, p.SellPrice, p.CostPrice, p.IsActive);

    private static PromotionDetailDto Detail(PromotionStatus status, PromotionType type, IReadOnlyList<PromotionItemDto> items, decimal? combo = null,
        DateOnly? start = null, DateOnly? end = null, string? stoppedBy = null) =>
        new(
            PromotionListPresenterTests.Dto(8, status, start, end, type: type, stoppedBy: stoppedBy) with { Name = "Tết", ProductCount = items.Count },
            items, combo, "Theo tờ rơi");

    // ---- time parsing ----------------------------------------------------------------------------------

    [Theory]
    [InlineData("17:00", 17, 0)]
    [InlineData("7:30", 7, 30)]
    [InlineData(" 17h ", 17, 0)]
    [InlineData("17h30", 17, 30)]
    [InlineData("17g", 17, 0)]
    [InlineData("17.15", 17, 15)]
    [InlineData("1730", 17, 30)]
    [InlineData("730", 7, 30)]
    [InlineData("17", 17, 0)]
    [InlineData("0", 0, 0)]
    [InlineData("24h", 23, 59)]
    public void Times_are_read_as_typed_at_the_counter(string text, int hour, int minute)
    {
        Assert.True(PromotionEditPresenter.TryParseTime(text, out var time));
        Assert.Equal(new TimeOnly(hour, minute), time);
    }

    [Theory]
    [InlineData("25:00")]
    [InlineData("17:60")]
    [InlineData("abc")]
    [InlineData("1:2:3")]
    [InlineData("12345")]
    [InlineData("-1")]
    [InlineData("24:30")]
    [InlineData("h30")]
    public void Unreadable_times_fail(string text) => Assert.False(PromotionEditPresenter.TryParseTime(text, out _));

    [Fact]
    public void Blank_time_is_none()
    {
        Assert.True(PromotionEditPresenter.TryParseTime("  ", out var time));
        Assert.Null(time);
        Assert.Equal("17:05", PromotionEditPresenter.FormatTime(new TimeOnly(17, 5)));
        Assert.Equal(string.Empty, PromotionEditPresenter.FormatTime(null));
    }

    // ---- percent prices --------------------------------------------------------------------------------

    [Theory]
    [InlineData(32_000, 10, 28_800)]
    [InlineData(15_500, 10, 14_000)] // 13.950 to the nearest 100 ₫
    [InlineData(10_000, 33.3, 6_700)]
    [InlineData(12_000, 12, 10_600)] // 10.560
    [InlineData(1_000, 0.01, 999)] // rounding would give back 1.000 ₫: to the đồng instead
    [InlineData(500, 10, 450)] // below 1.000 ₫: to the đồng
    [InlineData(999, 0.5, 994)]
    public void Percent_prices_round_to_100_dong_but_stay_below_the_regular_price(decimal regular, decimal percent, decimal expected) =>
        Assert.Equal(expected, PromotionEditPresenter.PriceForPercent(regular, percent));

    [Theory]
    [InlineData(1, 50)] // nothing left
    [InlineData(32_000, 0)]
    [InlineData(32_000, 100)]
    [InlineData(32_000, -5)]
    [InlineData(0, 10)]
    public void Percent_prices_that_make_no_sense_are_null(decimal regular, decimal percent) =>
        Assert.Null(PromotionEditPresenter.PriceForPercent(regular, percent));

    // ---- initial state ---------------------------------------------------------------------------------

    [Fact]
    public void New_promotion_runs_a_week_from_today()
    {
        var (host, presenter, _) = Create(PromotionType.SpecialPrice);
        using var __ = host;

        Assert.True(presenter.IsNew);
        Assert.False(presenter.IsReadOnly);
        Assert.Equal("Tạo khuyến mãi – Giá khuyến mãi", presenter.Title);
        Assert.Equal(Today, presenter.InitialStartDate);
        Assert.Equal(Today.AddDays(6), presenter.InitialEndDate);
        Assert.Equal(PromotionDays.Every, presenter.InitialDays);
        Assert.False(presenter.InitialUseTimeWindow);
        Assert.Empty(presenter.Lines);
        Assert.DoesNotContain("Trạng thái", presenter.Header);
    }

    [Fact]
    public void Editing_shows_the_saved_values()
    {
        var detail = Detail(PromotionStatus.Running, PromotionType.SpecialPrice, [Item(Milk, PromotionItemRole.Discounted, price: 28_000)]) with
        {
            Promotion = PromotionListPresenterTests.Dto(8, PromotionStatus.Running, Today.AddDays(-2), Today.AddDays(3),
                PromotionDays.Friday, new TimeOnly(17, 0), new TimeOnly(19, 30)) with { Name = "Giờ vàng" },
        };
        var (host, presenter, _) = Create(new PromotionEditorRequest(PromotionType.SpecialPrice, detail));
        using var __ = host;

        Assert.False(presenter.IsNew);
        Assert.Equal("Sửa khuyến mãi KM0008", presenter.Title);
        Assert.Equal("Giờ vàng", presenter.InitialName);
        Assert.Equal(Today.AddDays(-2), presenter.InitialStartDate);
        Assert.Equal(Today.AddDays(3), presenter.InitialEndDate);
        Assert.Equal(PromotionDays.Friday, presenter.InitialDays);
        Assert.True(presenter.InitialUseTimeWindow);
        Assert.Equal("17:00", presenter.InitialStartTime);
        Assert.Equal("19:30", presenter.InitialEndTime);
        Assert.Equal("Theo tờ rơi", presenter.InitialNote);
        Assert.Equal(28_000, Assert.Single(presenter.Lines).Price);
        Assert.Contains("Trạng thái: Đang chạy.", presenter.Header);
    }

    [Fact]
    public void A_stopped_promotion_opens_read_only_with_who_stopped_it()
    {
        var detail = Detail(PromotionStatus.Stopped, PromotionType.SpecialPrice, [Item(Milk, PromotionItemRole.Discounted, price: 28_000)], stoppedBy: "quanly");
        var (host, presenter, _) = Create(new PromotionEditorRequest(PromotionType.SpecialPrice, detail));
        using var __ = host;

        Assert.True(presenter.IsReadOnly);
        Assert.Equal("Khuyến mãi KM0008", presenter.Title);
        Assert.Contains("Đã dừng lúc 19/11/2026 15:00 bởi quanly", presenter.Header);
        Assert.Contains("Sao chép", presenter.Header);
    }

    [Fact]
    public void Without_permission_everything_is_read_only()
    {
        var detail = Detail(PromotionStatus.Running, PromotionType.SpecialPrice, [Item(Milk, PromotionItemRole.Discounted, price: 28_000)]);
        var (host, presenter, view) = Create(new PromotionEditorRequest(PromotionType.SpecialPrice, detail), canManage: false);
        using var __ = host;

        Assert.True(presenter.IsReadOnly);
        Assert.Contains("bạn chỉ xem được", presenter.Header);
        presenter.AddProduct(Coke);
        presenter.UpdateLine(0, 1, 1_000);
        presenter.RemoveLine(0);
        Assert.Equal(28_000, Assert.Single(presenter.Lines).Price);
        Assert.Empty(view.Rendered);
    }

    [Fact]
    public async Task Saving_read_only_refuses_without_calling_the_service()
    {
        var detail = Detail(PromotionStatus.Stopped, PromotionType.SpecialPrice, [Item(Milk, PromotionItemRole.Discounted, price: 28_000)]);
        var (host, presenter, _) = Create(new PromotionEditorRequest(PromotionType.SpecialPrice, detail));
        using var __ = host;

        Assert.Equal("Khuyến mãi KM0008 đã dừng, không sửa được nữa.", await presenter.SaveAsync());
        Assert.Empty(host.Promotions.Calls);
    }

    [Fact]
    public void Copy_starts_today_for_the_same_length_and_drops_products_no_longer_sold()
    {
        var detail = Detail(PromotionStatus.Ended, PromotionType.ComboPrice,
            [Item(Noodle, PromotionItemRole.ComboPart, 2), Item(Old, PromotionItemRole.ComboPart), Item(Egg, PromotionItemRole.ComboPart)],
            combo: 9_000, start: Today.AddDays(-30), end: Today.AddDays(-21));
        var (host, presenter, _) = Create(new PromotionEditorRequest(PromotionType.ComboPrice, detail, Copy: true));
        using var __ = host;

        Assert.True(presenter.IsNew);
        Assert.Null(presenter.Detail);
        Assert.False(presenter.IsReadOnly);
        Assert.Equal("Sao chép khuyến mãi KM0008", presenter.Title);
        Assert.Equal("Tết", presenter.InitialName);
        Assert.Equal(Today, presenter.InitialStartDate);
        Assert.Equal(Today.AddDays(9), presenter.InitialEndDate); // 10 days like the original
        Assert.Equal(9_000, presenter.InitialComboPrice);
        Assert.Equal(new[] { Noodle.Id, Egg.Id }, presenter.Lines.Select(l => l.ProductId));
        Assert.Equal(new[] { "Bánh ngừng bán" }, presenter.DroppedOnCopy);
        Assert.Contains("Đã bỏ sản phẩm ngừng kinh doanh: Bánh ngừng bán.", presenter.Header);
        Assert.DoesNotContain("Trạng thái", presenter.Header);
    }

    [Fact]
    public void A_request_whose_type_does_not_match_the_promotion_is_a_bug()
    {
        using var host = new TestHost(Permissions.PromotionsManage);
        var detail = Detail(PromotionStatus.Running, PromotionType.ComboPrice, []);
        Assert.Throws<ArgumentException>(() => host.Get<PromotionEditPresenter>().For(new PromotionEditorRequest(PromotionType.SpecialPrice, detail)));
    }

    // ---- products --------------------------------------------------------------------------------------

    [Fact]
    public async Task Add_product_searches_only_products_on_sale_and_adds_a_line_without_price()
    {
        var (host, presenter, view) = Create(PromotionType.SpecialPrice);
        using var __ = host;
        view.Picks.Enqueue(Milk);

        await presenter.AddProductAsync();

        Assert.Equal((4, "Chọn sản phẩm khuyến mãi"), Assert.Single(view.PickerCalls));
        var line = Assert.Single(presenter.Lines);
        Assert.Equal(PromotionItemRole.Discounted, line.Role);
        Assert.Null(line.Price);
        Assert.Equal(32_000, line.RegularPrice);
        Assert.Equal(new int?[] { 0 }, view.Rendered);
        Assert.Contains("1 dòng chưa có giá khuyến mãi", view.Summary!.Value.Text);
    }

    [Fact]
    public async Task The_catalogue_is_loaded_once()
    {
        var (host, presenter, view) = Create(PromotionType.ComboPrice);
        using var __ = host;
        view.Picks.Enqueue(Noodle);
        view.Picks.Enqueue(Egg);

        await presenter.AddProductAsync();
        await presenter.AddProductAsync();

        Assert.Equal(1, host.Products.Calls.Count(c => c == "list"));
        Assert.All(presenter.Lines, l => Assert.Equal(PromotionItemRole.ComboPart, l.Role));
        Assert.Equal(2, presenter.Lines.Count);
    }

    [Fact]
    public async Task Catalogue_that_cannot_be_read_shows_the_error_and_opens_no_search()
    {
        var (host, presenter, view) = Create(PromotionType.SpecialPrice);
        using var __ = host;
        host.Products.FailWith = Error.Forbidden();

        await presenter.AddProductAsync();

        Assert.Equal(new[] { Error.Forbidden().Message }, view.Errors);
        Assert.Empty(view.PickerCalls);
    }

    [Fact]
    public void Adding_a_product_twice_selects_the_existing_line()
    {
        var (host, presenter, view) = Create(PromotionType.SpecialPrice);
        using var __ = host;
        presenter.AddProduct(Milk);
        presenter.AddProduct(Coke);

        presenter.AddProduct(Milk);

        Assert.Equal(2, presenter.Lines.Count);
        Assert.Equal(0, view.Rendered.Last());
        Assert.Contains("đã có trong chương trình – sửa ở dòng 1", Assert.Single(view.Errors));
    }

    [Fact]
    public void A_product_no_longer_sold_cannot_be_added()
    {
        var (host, presenter, view) = Create(PromotionType.SpecialPrice);
        using var __ = host;

        presenter.AddProduct(Old);

        Assert.Empty(presenter.Lines);
        Assert.Equal(new[] { "Sản phẩm \"Bánh ngừng bán\" đã ngừng kinh doanh." }, view.Warnings);
    }

    [Fact]
    public void Update_line_sets_the_price_of_a_discounted_line_and_the_quantity_of_a_combo_part()
    {
        var (host, special, _) = Create(PromotionType.SpecialPrice);
        using var __ = host;
        special.AddProduct(Milk);
        special.UpdateLine(0, quantity: 5, price: 28_000);
        Assert.Equal((1, (decimal?)28_000), (special.Lines[0].Quantity, special.Lines[0].Price));
        Assert.Equal(4_000, special.Lines[0].Saving);
        Assert.Equal(12.5m, special.Lines[0].SavingPercent);
        special.UpdateLine(0, 1, 0);
        Assert.Null(special.Lines[0].Price);

        var (host2, combo, _) = Create(PromotionType.ComboPrice);
        using var ___ = host2;
        combo.AddProduct(Noodle);
        combo.UpdateLine(0, quantity: 3, price: 1_000);
        Assert.Equal((3, (decimal?)null), (combo.Lines[0].Quantity, combo.Lines[0].Price));
    }

    [Fact]
    public void Update_or_remove_out_of_range_is_ignored()
    {
        var (host, presenter, view) = Create(PromotionType.SpecialPrice);
        using var __ = host;
        presenter.AddProduct(Milk);
        var rendered = view.Rendered.Count;

        presenter.UpdateLine(3, 1, 1_000);
        presenter.UpdateLine(-1, 1, 1_000);
        presenter.RemoveLine(5);

        Assert.Single(presenter.Lines);
        Assert.Equal(rendered, view.Rendered.Count);
    }

    [Fact]
    public void Removing_the_last_line_selects_the_one_before()
    {
        var (host, presenter, view) = Create(PromotionType.SpecialPrice);
        using var __ = host;
        presenter.AddProduct(Milk);
        presenter.AddProduct(Coke);

        presenter.RemoveLine(1);
        Assert.Equal(0, view.Rendered.Last());
        presenter.RemoveLine(0);
        Assert.Null(view.Rendered.Last());
        Assert.Empty(presenter.Lines);
    }

    [Fact]
    public void Percent_fills_every_line_and_names_the_ones_it_cannot_price()
    {
        var (host, presenter, view) = Create(PromotionType.SpecialPrice);
        using var __ = host;
        presenter.AddProduct(Milk);
        presenter.AddProduct(Coke);
        presenter.AddProduct(Product(9, "Kẹo 1 đồng", cost: 0, sell: 1));

        presenter.ApplyPercent(10);

        Assert.Equal(new decimal?[] { 28_800, 9_000, null }, presenter.Lines.Select(l => l.Price));
        Assert.Contains("Kẹo 1 đồng", Assert.Single(view.Warnings));
        Assert.Contains("giảm 10%", view.Summary!.Value.Text);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(-3)]
    public void Percent_outside_1_to_99_is_refused(decimal percent)
    {
        var (host, presenter, view) = Create(PromotionType.SpecialPrice);
        using var __ = host;
        presenter.AddProduct(Milk);

        presenter.ApplyPercent(percent);

        Assert.Null(presenter.Lines[0].Price);
        Assert.Equal(new[] { "Nhập mức giảm từ 1 đến 99%." }, view.Warnings);
    }

    [Fact]
    public void Percent_needs_products_first()
    {
        var (host, presenter, view) = Create(PromotionType.SpecialPrice);
        using var __ = host;

        presenter.ApplyPercent(10);

        Assert.Equal(new[] { "Thêm sản phẩm trước khi giảm theo %." }, view.Warnings);
    }

    [Fact]
    public async Task Buy_x_get_y_picks_one_product_to_buy_and_one_to_give()
    {
        var (host, presenter, view) = Create(PromotionType.BuyXGetY);
        using var __ = host;
        view.Picks.Enqueue(Egg);
        view.Picks.Enqueue(Noodle);

        await presenter.PickRoleProductAsync(PromotionItemRole.Gift);
        await presenter.PickRoleProductAsync(PromotionItemRole.Buy);

        Assert.Equal(new[] { "Chọn sản phẩm tặng", "Chọn sản phẩm mua" }, view.PickerCalls.Select(c => c.Title));
        Assert.Equal(new[] { (PromotionItemRole.Buy, Noodle.Id, 2), (PromotionItemRole.Gift, Egg.Id, 1) },
            presenter.Lines.Select(l => (l.Role, l.ProductId, l.Quantity)));
        Assert.Equal(0, view.Rendered.Last()); // the line just picked
    }

    [Fact]
    public void Changing_the_product_of_a_role_keeps_its_quantity()
    {
        var (host, presenter, _) = Create(PromotionType.BuyXGetY);
        using var __ = host;
        presenter.SetRoleProduct(PromotionItemRole.Buy, Coke);
        presenter.UpdateLine(0, 3, null);

        presenter.SetRoleProduct(PromotionItemRole.Buy, Noodle);

        var line = Assert.Single(presenter.Lines);
        Assert.Equal((Noodle.Id, 3), (line.ProductId, line.Quantity));
    }

    [Fact]
    public void Gift_same_as_buy_needs_the_product_to_buy_first()
    {
        var (host, presenter, view) = Create(PromotionType.BuyXGetY);
        using var __ = host;

        presenter.GiftSameAsBuy();
        Assert.Equal(new[] { "Chọn sản phẩm mua trước." }, view.Warnings);

        presenter.SetRoleProduct(PromotionItemRole.Buy, Coke);
        presenter.GiftSameAsBuy();

        Assert.Equal(new[] { (PromotionItemRole.Buy, Coke.Id, 2), (PromotionItemRole.Gift, Coke.Id, 1) },
            presenter.Lines.Select(l => (l.Role, l.ProductId, l.Quantity)));
        Assert.Contains("Mua 2 Coca lon (20.000 ₫) tặng 1 Coca lon (trị giá 10.000 ₫) · khách được lợi 33,3%", view.Summary!.Value.Text);
        // 3 cans cost 21.000 ₫ for 20.000 ₫ taken: a 30% margin cannot pay for "mua 2 tặng 1".
        Assert.Equal(Tone.Danger, view.Summary!.Value.Tone);
    }

    [Fact]
    public void Add_product_does_nothing_for_buy_x_get_y_and_role_products_nothing_for_other_types()
    {
        var (host, buyX, _) = Create(PromotionType.BuyXGetY);
        using var __ = host;
        buyX.AddProduct(Coke);
        Assert.Empty(buyX.Lines);

        var (host2, special, _) = Create(PromotionType.SpecialPrice);
        using var ___ = host2;
        special.SetRoleProduct(PromotionItemRole.Buy, Coke);
        special.GiftSameAsBuy();
        Assert.Empty(special.Lines);
    }

    // ---- summary ---------------------------------------------------------------------------------------

    [Fact]
    public void Special_price_summary_shows_the_saving_range()
    {
        var (host, presenter, _) = Create(PromotionType.SpecialPrice);
        using var __ = host;
        presenter.AddProduct(Milk);
        presenter.AddProduct(Coke);
        presenter.UpdateLine(0, 1, 28_000);
        presenter.UpdateLine(1, 1, 9_000);

        var (text, tone) = presenter.Summarize(null);

        Assert.Equal("2 sản phẩm · giảm từ 10% đến 12,5%", text);
        Assert.Equal(Tone.Success, tone);
    }

    [Fact]
    public void Special_price_at_or_below_cost_is_red_and_not_cheaper_is_amber()
    {
        var (host, presenter, _) = Create(PromotionType.SpecialPrice);
        using var __ = host;
        presenter.AddProduct(Milk);
        presenter.UpdateLine(0, 1, 32_000);
        Assert.Equal(Tone.Warning, presenter.Summarize(null).Tone);
        Assert.Equal(Tone.Warning, presenter.Lines[0].Tone);

        presenter.UpdateLine(0, 1, 26_000); // = cost
        var (text, tone) = presenter.Summarize(null);
        Assert.Equal(Tone.Danger, tone);
        Assert.Contains("Bán không có lãi: Sữa TH 1L (giá vốn 26.000 ₫).", text);
        Assert.True(presenter.Lines[0].BelowCost);
        Assert.Equal(Tone.Danger, presenter.Lines[0].Tone);
    }

    [Fact]
    public void Product_without_cost_is_never_called_a_loss()
    {
        var (host, presenter, _) = Create(PromotionType.SpecialPrice);
        using var __ = host;
        presenter.AddProduct(Product(9, "Hàng mới", cost: 0, sell: 10_000));
        presenter.UpdateLine(0, 1, 1_000);

        Assert.Equal(Tone.Success, presenter.Summarize(null).Tone);
    }

    [Fact]
    public void Buy_x_get_y_that_gives_away_more_than_the_margin_is_red()
    {
        var (host, presenter, _) = Create(PromotionType.BuyXGetY);
        using var __ = host;
        presenter.SetRoleProduct(PromotionItemRole.Buy, Noodle); // 2 × 3.500 = 7.000 paid
        presenter.SetRoleProduct(PromotionItemRole.Gift, Milk);  // cost 2 × 3.000 + 26.000 = 32.000

        var (text, tone) = presenter.Summarize(null);

        Assert.Equal(Tone.Danger, tone);
        Assert.Contains("tiền thu 7.000 ₫ không cao hơn giá vốn cả hàng mua và hàng tặng (32.000 ₫)", text);
    }

    [Fact]
    public void Buy_x_get_y_with_profit_shows_the_margin_per_deal()
    {
        var (host, presenter, _) = Create(PromotionType.BuyXGetY);
        using var __ = host;
        presenter.SetRoleProduct(PromotionItemRole.Buy, Coke);
        presenter.UpdateLine(0, 3, null); // 30.000 paid
        presenter.SetRoleProduct(PromotionItemRole.Gift, Egg); // cost 21.000 + 2.500

        var (text, tone) = presenter.Summarize(null);

        Assert.Equal(Tone.Success, tone);
        Assert.EndsWith("lãi mỗi lần 6.500 ₫", text);
    }

    [Theory]
    [InlineData(null, Tone.Muted, "nhập giá combo")]
    [InlineData(6_500, Tone.Warning, "phải thấp hơn tổng giá mua lẻ")]
    [InlineData(6_000, Tone.Success, "→ combo 6.000 ₫ (giảm 500 ₫, 7,7%) · lãi 500 ₫/combo")]
    [InlineData(5_500, Tone.Danger, "Bán không có lãi: giá combo không cao hơn giá vốn (5.500 ₫).")]
    public void Combo_summary_compares_with_buying_singly_and_with_cost(int? price, Tone expectedTone, string expectedText)
    {
        var (host, presenter, _) = Create(PromotionType.ComboPrice);
        using var __ = host;
        presenter.AddProduct(Noodle);
        presenter.AddProduct(Egg);

        var (text, tone) = presenter.Summarize(price);

        Assert.StartsWith("1 combo: 1 Mì Hảo Hảo + 1 Trứng gà · mua lẻ 6.500 ₫", text);
        Assert.Contains(expectedText, text);
        Assert.Equal(expectedTone, tone);
    }

    [Fact]
    public void Combo_of_a_single_unit_is_flagged()
    {
        var (host, presenter, _) = Create(PromotionType.ComboPrice);
        using var __ = host;
        presenter.AddProduct(Noodle);

        var (text, tone) = presenter.Summarize(3_000);

        Assert.Contains("Combo cần ít nhất 2 sản phẩm", text);
        Assert.Equal(Tone.Warning, tone);
    }

    [Fact]
    public void Lines_of_products_no_longer_sold_turn_the_summary_red()
    {
        var detail = Detail(PromotionStatus.Running, PromotionType.SpecialPrice,
            [Item(Milk, PromotionItemRole.Discounted, price: 28_000), Item(Old, PromotionItemRole.Discounted, price: 7_000)]);
        var (host, presenter, _) = Create(new PromotionEditorRequest(PromotionType.SpecialPrice, detail));
        using var __ = host;

        var (text, tone) = presenter.Summarize(null);

        Assert.Equal(Tone.Danger, tone);
        Assert.Contains("Đã ngừng kinh doanh: Bánh ngừng bán – bỏ các dòng này trước khi lưu.", text);
    }

    // ---- save --------------------------------------------------------------------------------------------

    private static (TestHost, PromotionEditPresenter, FakeEditView) MilkAt(decimal? price)
    {
        var created = Create(PromotionType.SpecialPrice);
        created.Presenter.AddProduct(Milk);
        created.Presenter.UpdateLine(0, 1, price);
        return created;
    }

    [Fact]
    public async Task Save_creates_the_promotion_with_what_was_typed()
    {
        var (host, presenter, view) = MilkAt(28_000);
        using var __ = host;
        view.PromotionName = "  Giờ vàng sữa  ";
        view.Days = PromotionDays.Saturday | PromotionDays.Sunday;
        view.UseTimeWindow = true;
        view.StartTimeText = "17h";
        view.EndTimeText = "19:00";
        view.Note = " NCC hỗ trợ ";

        Assert.Null(await presenter.SaveAsync());

        var request = host.Promotions.LastRequest!;
        Assert.Equal("create:Giờ vàng sữa", Assert.Single(host.Promotions.Calls));
        Assert.Equal(PromotionType.SpecialPrice, request.Type);
        Assert.Equal((Today, Today.AddDays(6)), (request.StartDate, request.EndDate));
        Assert.Equal(PromotionDays.Saturday | PromotionDays.Sunday, request.Days);
        Assert.Equal((new TimeOnly(17, 0), new TimeOnly(19, 0)), (request.StartTime!.Value, request.EndTime!.Value));
        Assert.Equal("NCC hỗ trợ", request.Note);
        Assert.Null(request.ComboPrice);
        Assert.Equal(new PromotionItemInput(Milk.Id, PromotionItemRole.Discounted, 1, 28_000), Assert.Single(request.Items));
        Assert.Empty(view.Questions);
    }

    [Fact]
    public async Task Hours_typed_while_the_window_is_off_are_ignored()
    {
        var (host, presenter, view) = MilkAt(28_000);
        using var __ = host;
        view.StartTimeText = "abc";

        Assert.Null(await presenter.SaveAsync());
        Assert.Null(host.Promotions.LastRequest!.StartTime);
        Assert.Null(host.Promotions.LastRequest!.EndTime);
    }

    [Fact]
    public async Task Save_of_an_edit_updates_by_id()
    {
        var detail = Detail(PromotionStatus.Running, PromotionType.SpecialPrice, [Item(Milk, PromotionItemRole.Discounted, price: 28_000)],
            start: Today.AddDays(-3), end: Today.AddDays(3));
        var (host, presenter, view) = Create(new PromotionEditorRequest(PromotionType.SpecialPrice, detail));
        using var __ = host;
        view.StartDate = Today.AddDays(-3); // a running promotion keeps its past start date

        Assert.Null(await presenter.SaveAsync());

        Assert.Equal("update:8:Giờ vàng", Assert.Single(host.Promotions.Calls));
    }

    [Fact]
    public async Task Service_refusal_is_shown_in_the_banner()
    {
        var (host, presenter, _) = MilkAt(28_000);
        using var __ = host;
        host.Promotions.SaveFailsWith = PromotionErrors.Stopped("KM0008");

        Assert.Equal(PromotionErrors.Stopped("KM0008").Message, await presenter.SaveAsync());
    }

    [Fact]
    public async Task Missing_promotional_price_points_at_the_line()
    {
        var (host, presenter, view) = MilkAt(null);
        using var __ = host;

        Assert.Equal("Dòng 1: nhập giá khuyến mãi cho \"Sữa TH 1L\".", await presenter.SaveAsync());
        Assert.Equal(PromotionField.Lines, view.Focused.Last());
        Assert.Equal(0, view.Rendered.Last());
        Assert.Empty(host.Promotions.Calls);
    }

    [Fact]
    public async Task Price_not_below_todays_price_is_refused_before_the_service()
    {
        var (host, presenter, _) = MilkAt(32_000);
        using var __ = host;

        Assert.Equal("Dòng 1: giá khuyến mãi của \"Sữa TH 1L\" (32.000 ₫) phải thấp hơn giá bán hiện tại (32.000 ₫/hộp).", await presenter.SaveAsync());
        Assert.Empty(host.Promotions.Calls);
    }

    [Fact]
    public async Task No_product_is_refused()
    {
        var (host, presenter, view) = Create(PromotionType.ComboPrice);
        using var __ = host;
        view.ComboPrice = 5_000;

        Assert.Equal("Chọn ít nhất một sản phẩm cho chương trình khuyến mãi.", await presenter.SaveAsync());
        Assert.Equal(PromotionField.Lines, view.Focused.Last());
    }

    [Fact]
    public async Task A_line_whose_product_stopped_selling_must_be_removed()
    {
        var detail = Detail(PromotionStatus.Running, PromotionType.SpecialPrice,
            [Item(Milk, PromotionItemRole.Discounted, price: 28_000), Item(Old, PromotionItemRole.Discounted, price: 7_000)]);
        var (host, presenter, view) = Create(new PromotionEditorRequest(PromotionType.SpecialPrice, detail));
        using var __ = host;

        Assert.Equal("Dòng 2: \"Bánh ngừng bán\" đã ngừng kinh doanh – bỏ dòng này.", await presenter.SaveAsync());
        Assert.Equal(1, view.Rendered.Last());
        Assert.Empty(host.Promotions.Calls);
    }

    [Fact]
    public async Task Buy_x_get_y_needs_both_products()
    {
        var (host, presenter, view) = Create(PromotionType.BuyXGetY);
        using var __ = host;
        Assert.Equal("Chọn sản phẩm mua và sản phẩm tặng.", await presenter.SaveAsync());

        presenter.SetRoleProduct(PromotionItemRole.Buy, Coke);
        Assert.Equal("Chọn sản phẩm tặng (hoặc \"Tặng chính sản phẩm này\").", await presenter.SaveAsync());

        presenter.SetRoleProduct(PromotionItemRole.Gift, Egg);
        presenter.UpdateLine(1, 0, null);
        Assert.Equal($"Dòng 2: số lượng phải từ 1 đến {Promotion.MaxQuantity}.", await presenter.SaveAsync());

        presenter.UpdateLine(1, 1, null);
        Assert.Null(await presenter.SaveAsync());
        Assert.Equal(new[] { new PromotionItemInput(Coke.Id, PromotionItemRole.Buy, 2), new PromotionItemInput(Egg.Id, PromotionItemRole.Gift, 1) },
            host.Promotions.LastRequest!.Items);
    }

    [Fact]
    public async Task Blank_name_focuses_the_name()
    {
        var (host, presenter, view) = MilkAt(28_000);
        using var __ = host;
        view.PromotionName = "   ";

        Assert.Equal("Tên chương trình khuyến mãi không được để trống.", await presenter.SaveAsync());
        Assert.Equal(PromotionField.Name, view.Focused.Last());
        Assert.Empty(host.Promotions.Calls);
    }

    [Theory]
    [InlineData(true, false, PromotionField.StartDate, "Chọn ngày bắt đầu.")]
    [InlineData(false, true, PromotionField.EndDate, "Chọn ngày kết thúc.")]
    public async Task Missing_dates_are_refused(bool noStart, bool noEnd, PromotionField field, string message)
    {
        var (host, presenter, view) = MilkAt(28_000);
        using var __ = host;
        if (noStart)
        {
            view.StartDate = null;
        }

        if (noEnd)
        {
            view.EndDate = null;
        }

        Assert.Equal(message, await presenter.SaveAsync());
        Assert.Equal(field, view.Focused.Last());
    }

    [Theory]
    [InlineData("", "19:00", PromotionField.StartTime, "Nhập giờ bắt đầu, ví dụ 17:00.")]
    [InlineData("25h", "19:00", PromotionField.StartTime, "Nhập giờ bắt đầu, ví dụ 17:00.")]
    [InlineData("17:00", "", PromotionField.EndTime, "Nhập giờ kết thúc, ví dụ 19:00.")]
    [InlineData("19:00", "17:00", PromotionField.EndTime, "Giờ kết thúc phải sau giờ bắt đầu (khung giờ không qua nửa đêm).")]
    [InlineData("22:00", "2:00", PromotionField.EndTime, "Giờ kết thúc phải sau giờ bắt đầu (khung giờ không qua nửa đêm).")]
    public async Task Bad_hours_are_refused(string from, string to, PromotionField field, string message)
    {
        var (host, presenter, view) = MilkAt(28_000);
        using var __ = host;
        view.UseTimeWindow = true;
        view.StartTimeText = from;
        view.EndTimeText = to;

        Assert.Equal(message, await presenter.SaveAsync());
        Assert.Equal(field, view.Focused.Last());
        Assert.Empty(host.Promotions.Calls);
    }

    [Fact]
    public async Task End_before_start_is_refused()
    {
        var (host, presenter, view) = MilkAt(28_000);
        using var __ = host;
        view.EndDate = Today.AddDays(-1);

        Assert.Equal("Ngày kết thúc phải sau hoặc bằng ngày bắt đầu.", await presenter.SaveAsync());
        Assert.Equal(PromotionField.EndDate, view.Focused.Last());
    }

    [Fact]
    public async Task A_promotion_that_already_ended_is_refused()
    {
        var (host, presenter, view) = MilkAt(28_000);
        using var __ = host;
        view.StartDate = Today.AddDays(-5);
        view.EndDate = Today.AddDays(-1);

        Assert.Equal(PromotionErrors.AlreadyEnded.Message, await presenter.SaveAsync());
        Assert.Equal(PromotionField.EndDate, view.Focused.Last());
    }

    [Fact]
    public async Task Ending_today_is_allowed()
    {
        var (host, presenter, view) = MilkAt(28_000);
        using var __ = host;
        view.EndDate = Today;

        Assert.Null(await presenter.SaveAsync());
    }

    [Fact]
    public async Task Weekdays_that_never_occur_in_the_dates_are_refused()
    {
        var (host, presenter, view) = MilkAt(28_000);
        using var __ = host;
        view.EndDate = Today.AddDays(1); // Friday – Saturday
        view.Days = PromotionDays.Monday;

        Assert.Equal("Không có ngày nào trong khoảng thời gian rơi vào các thứ đã chọn.", await presenter.SaveAsync());
        Assert.Equal(PromotionField.Days, view.Focused.Last());
    }

    [Fact]
    public async Task More_than_366_days_is_refused()
    {
        var (host, presenter, view) = MilkAt(28_000);
        using var __ = host;
        view.EndDate = Today.AddDays(PromotionSchedule.MaxDays);

        Assert.Equal($"Một chương trình khuyến mãi chạy tối đa {PromotionSchedule.MaxDays} ngày.", await presenter.SaveAsync());
        Assert.Equal(PromotionField.EndDate, view.Focused.Last());
    }

    [Fact]
    public async Task Combo_price_not_below_its_parts_is_refused()
    {
        var (host, presenter, view) = Create(PromotionType.ComboPrice);
        using var __ = host;
        presenter.AddProduct(Noodle);
        presenter.AddProduct(Egg);
        view.ComboPrice = 6_500;

        Assert.Equal("Giá combo (6.500 ₫) phải thấp hơn tổng giá mua lẻ (6.500 ₫).", await presenter.SaveAsync());
        Assert.Equal(PromotionField.ComboPrice, view.Focused.Last());
        Assert.Empty(host.Promotions.Calls);
    }

    [Fact]
    public async Task Combo_without_price_is_refused_by_the_validator()
    {
        var (host, presenter, view) = Create(PromotionType.ComboPrice);
        using var __ = host;
        presenter.AddProduct(Noodle);
        presenter.AddProduct(Egg);

        Assert.Equal("Nhập giá combo.", await presenter.SaveAsync());
        Assert.Equal(PromotionField.ComboPrice, view.Focused.Last());
    }

    [Fact]
    public async Task Combo_is_saved_with_quantities_and_price()
    {
        var (host, presenter, view) = Create(PromotionType.ComboPrice);
        using var __ = host;
        presenter.AddProduct(Noodle);
        presenter.UpdateLine(0, 3, null);
        view.ComboPrice = 10_000;

        Assert.Null(await presenter.SaveAsync());

        var request = host.Promotions.LastRequest!;
        Assert.Equal(10_000, request.ComboPrice);
        Assert.Equal(new PromotionItemInput(Noodle.Id, PromotionItemRole.ComboPart, 3), Assert.Single(request.Items));
    }

    [Fact]
    public async Task A_loss_must_be_confirmed_in_red()
    {
        var (host, presenter, view) = MilkAt(25_000);
        using var __ = host;
        view.ConfirmAnswer = false;

        Assert.Equal(string.Empty, await presenter.SaveAsync());
        Assert.Single(view.DangerQuestions);
        Assert.Equal(PromotionField.Lines, view.Focused.Last());
        Assert.Empty(host.Promotions.Calls);

        view.ConfirmAnswer = true;
        Assert.Null(await presenter.SaveAsync());
        Assert.Single(host.Promotions.Calls);
    }

    [Fact]
    public async Task A_combo_sold_at_a_loss_asks_and_focuses_the_combo_price_when_declined()
    {
        var (host, presenter, view) = Create(PromotionType.ComboPrice);
        using var __ = host;
        presenter.AddProduct(Noodle);
        presenter.AddProduct(Egg);
        view.ComboPrice = 5_000;
        view.ConfirmAnswer = false;

        Assert.Equal(string.Empty, await presenter.SaveAsync());
        Assert.Equal(PromotionField.ComboPrice, view.Focused.Last());
    }

    [Fact]
    public void Refresh_summary_reads_the_combo_price_from_the_view()
    {
        var (host, presenter, view) = Create(PromotionType.ComboPrice);
        using var __ = host;
        presenter.AddProduct(Noodle);
        presenter.AddProduct(Egg);
        view.ComboPrice = 6_000;

        presenter.RefreshSummary();

        Assert.Contains("→ combo 6.000 ₫", view.Summary!.Value.Text);
    }
}
