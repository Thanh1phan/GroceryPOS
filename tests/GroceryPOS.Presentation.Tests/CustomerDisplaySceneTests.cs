using GroceryPOS.Application.Common;
using GroceryPOS.Application.Payments;
using GroceryPOS.Application.Sales;
using GroceryPOS.Presentation.Sales;

namespace GroceryPOS.Presentation.Tests;

public sealed class CustomerDisplaySceneTests
{
    private static readonly PosProductDto Milk = new(1, "SUA01", null, "Sữa tươi Vinamilk 1L", "hộp", 35_000, 5, 20, false);

    private static PosCart Cart(int lines)
    {
        var cart = new PosCart();
        for (var i = 1; i <= lines; i++)
        {
            cart.Add(Milk with { Id = i, Name = $"SP {i}" });
        }

        return cart;
    }

    private static CustomerDisplayState Shopping(int lines) => CustomerDisplayState.FromCart(Cart(lines), "Tạp hóa Cô Ba");

    private static SceneText TextOf(CustomerDisplayScene scene, string text) => Assert.Single(scene.Texts, t => t.Text == text);

    [Fact]
    public void Welcome_shows_the_store_and_a_centred_greeting_without_an_amount_panel()
    {
        var scene = CustomerDisplayScene.Compose(CustomerDisplayState.Welcome("Tạp hóa Cô Ba"), 1024, 768);

        Assert.Equal(CustomerDisplayArrangement.Welcome, scene.Arrangement);
        Assert.DoesNotContain(scene.Fills, f => f.Paint == ScenePaint.Panel);
        Assert.Equal(SceneInk.OnHeader, TextOf(scene, "Tạp hóa Cô Ba").Ink);
        var greeting = TextOf(scene, "Xin chào quý khách!");
        Assert.Equal(SceneAlign.Center, greeting.Align);
        Assert.InRange(greeting.Bounds.Y + (greeting.Bounds.Height / 2), 768 / 2 - 60, 768 / 2 + 60);
    }

    [Fact]
    public void A_wide_tv_puts_the_lines_left_and_the_amount_right()
    {
        var state = Shopping(3);
        var scene = CustomerDisplayScene.Compose(state, 1920, 1080);

        Assert.Equal(CustomerDisplayArrangement.SideBySide, scene.Arrangement);
        var panel = Assert.Single(scene.Fills, f => f.Paint == ScenePaint.Panel);
        var amount = TextOf(scene, state.AmountText);
        Assert.True(amount.Bounds.X >= panel.Bounds.X);
        Assert.Equal(SceneInk.Accent, amount.Ink);
        Assert.True(scene.Texts.Last(t => t.Text == "SP 3").Bounds.Right <= panel.Bounds.X);
        Assert.Equal(3, scene.VisibleLines);
        Assert.True(scene.ShowsLastItem);
    }

    [Fact]
    public void A_small_customer_screen_stacks_the_amount_under_the_lines()
    {
        var state = Shopping(3);
        var scene = CustomerDisplayScene.Compose(state, 800, 480);

        Assert.Equal(CustomerDisplayArrangement.Stacked, scene.Arrangement);
        var panel = Assert.Single(scene.Fills, f => f.Paint == ScenePaint.Panel);
        Assert.Equal(480, panel.Bounds.Bottom);
        Assert.True(TextOf(scene, state.AmountText).Bounds.Y >= panel.Bounds.Y);
        Assert.Equal(SceneAlign.Right, TextOf(scene, state.AmountText).Align);
        Assert.Equal(3, scene.VisibleLines);
    }

    [Fact]
    public void Type_grows_with_the_window()
    {
        var state = Shopping(3);
        var small = CustomerDisplayScene.Compose(state, 800, 480);
        var large = CustomerDisplayScene.Compose(state, 1920, 1080);

        Assert.True(TextOf(large, state.AmountText).FontSize > TextOf(small, state.AmountText).FontSize);
        Assert.True(large.Unit > small.Unit);
        Assert.InRange(large.Unit, CustomerDisplayScene.MinUnit, CustomerDisplayScene.MaxUnit);
    }

    [Fact]
    public void Long_carts_show_the_newest_lines_and_count_the_rest()
    {
        var scene = CustomerDisplayScene.Compose(Shopping(30), 1024, 768);

        Assert.InRange(scene.VisibleLines, 2, 29);
        Assert.Equal(30, scene.VisibleLines + scene.HiddenLines);
        Assert.Contains(scene.Texts, t => t.Text == $"… và {scene.HiddenLines} mặt hàng trước" && t.Ink == SceneInk.Muted);
        Assert.Contains(scene.Texts, t => t.Text == "SP 30");
        Assert.DoesNotContain(scene.Texts, t => t.Text == "SP 1");

        // The newest line is highlighted and is the lowest row of the list.
        var newest = scene.Texts.Last(t => t.Text == "SP 30");
        var highlight = Assert.Single(scene.Fills, f => f.Paint == ScenePaint.Highlight);
        Assert.Equal(highlight.Bounds.Y, newest.Bounds.Y);
        Assert.True(scene.Texts.Where(t => t.Text.StartsWith("SP ", StringComparison.Ordinal) && t.Text != "SP 30" && t != newest)
            .All(t => t.Bounds.Y < newest.Bounds.Y));
    }

    [Fact]
    public void Lines_left_out_of_the_state_are_counted_too()
    {
        var state = CustomerDisplayState.FromCart(Cart(10), "Tạp hóa", maxLines: 3);

        var scene = CustomerDisplayScene.Compose(state, 1024, 768);

        Assert.Equal(3, scene.VisibleLines);
        Assert.Equal(7, scene.HiddenLines);
        TextOf(scene, "… và 7 mặt hàng trước");
    }

    [Fact]
    public void Narrow_lists_drop_the_quantity_column_but_keep_the_amount()
    {
        var state = Shopping(2);
        var wide = CustomerDisplayScene.Compose(state, 1024, 768);
        var narrow = CustomerDisplayScene.Compose(state, 480, 640);

        Assert.Contains(wide.Texts, t => t.Text == state.Lines[0].Detail);
        Assert.DoesNotContain(narrow.Texts, t => t.Text == state.Lines[0].Detail);
        Assert.Contains(narrow.Texts, t => t.Text == state.Lines[0].Amount);
    }

    [Fact]
    public void On_a_short_window_the_last_item_gives_way_to_the_list()
    {
        var state = Shopping(6) with { DiscountText = "Tiết kiệm 10.000 ₫", MemberText = "Nguyễn Văn A · +21 điểm" };

        var tall = CustomerDisplayScene.Compose(state, 700, 900);
        var short_ = CustomerDisplayScene.Compose(state, 700, 320);

        Assert.True(tall.ShowsLastItem);
        Assert.Contains(tall.Texts, t => t.Text == state.LastItemDetail);
        Assert.True(short_.VisibleLines >= 2);
        Assert.Contains(short_.Texts, t => t.Text == state.AmountText);
        Assert.Contains(short_.Texts, t => t.Text == "Tiết kiệm 10.000 ₫" && t.Ink == SceneInk.Success);
    }

    [Fact]
    public void Thank_you_lists_the_payment_and_shows_the_change_in_green()
    {
        var state = CustomerDisplayState.ThankYou("Tạp hóa", 87_000, 100_000, 13_000, 8);

        var scene = CustomerDisplayScene.Compose(state, 1024, 768);

        Assert.False(scene.ShowsLastItem);
        Assert.Equal(4, scene.VisibleLines);
        TextOf(scene, "Khách đưa");
        TextOf(scene, "+8 điểm");
        var amount = scene.Texts.Where(t => t.Text == state.AmountText).MaxBy(t => t.FontSize)!;
        Assert.Equal(SceneInk.Success, amount.Ink);
        Assert.Equal(2, scene.Texts.Count(t => t.Text == state.AmountText)); // "Tiền thừa" row and the big amount
        Assert.DoesNotContain(scene.Fills, f => f.Paint == ScenePaint.Highlight);
        Assert.DoesNotContain(scene.Texts, t => t.Text == state.FooterText); // already listed above
    }

    private static CustomerDisplayState Transfer(string? footer = null) => Shopping(2) with
    {
        FooterText = footer,
        Transfer = TransferQr.For(
            new StoreProfile { BankBin = "970436", BankAccountNumber = "0071000123456", BankAccountName = "NGUYEN THI BA" },
            70_000,
            "TT261216174205"),
    };

    [Theory]
    [MemberData(nameof(Sizes))]
    public void A_transfer_shows_a_code_large_enough_to_scan(int width, int height)
    {
        var scene = CustomerDisplayScene.Compose(Transfer("Trả trước 70.000 ₫ · Ghi nợ 20.000 ₫"), width, height);

        Assert.Equal(CustomerDisplayArrangement.Transfer, scene.Arrangement);
        var qr = scene.Qr!;
        Assert.Equal(qr.Bounds.Width, qr.Bounds.Height);
        Assert.True(qr.Bounds.Width / qr.Code.Size >= 3, $"{qr.Bounds.Width} px for {qr.Code.Size} squares at {width}×{height}");
        TextOf(scene, "70.000 ₫");
        TextOf(scene, "0071000123456");
        TextOf(scene, "NGUYEN THI BA");
        TextOf(scene, "Nội dung: TT261216174205");
        Assert.All(scene.Texts, t =>
        {
            var overlap = t.Bounds.X < qr.Bounds.Right && qr.Bounds.X < t.Bounds.Right && t.Bounds.Y < qr.Bounds.Bottom && qr.Bounds.Y < t.Bounds.Bottom;
            Assert.False(overlap, $"'{t.Text}' covers the code at {width}×{height}");
        });
    }

    public static TheoryData<int, int> Sizes => new()
    {
        { 480, 320 },
        { 640, 400 },
        { 800, 480 },
        { 800, 600 },
        { 1024, 600 },
        { 1024, 768 },
        { 1280, 800 },
        { 1366, 768 },
        { 1920, 1080 },
        { 1080, 1920 },
        { 3840, 2160 },
    };

    [Theory]
    [MemberData(nameof(Sizes))]
    public void Nothing_overlaps_or_leaves_the_window(int width, int height)
    {
        var states = new[]
        {
            CustomerDisplayState.Welcome("Tạp hóa Cô Ba"),
            Shopping(1),
            Shopping(25) with { DiscountText = "Tiết kiệm 10.000 ₫", MemberText = "Nguyễn Văn A · +21 điểm" },
            CustomerDisplayState.ThankYou("Tạp hóa", 87_000, 100_000, 13_000, 8),
            Transfer("Trả trước 70.000 ₫ · Ghi nợ 20.000 ₫"),
        };

        foreach (var state in states)
        {
            var scene = CustomerDisplayScene.Compose(state, width, height);
            if (state.Mode != CustomerDisplayMode.Welcome)
            {
                Assert.Contains(scene.Texts, t => t.Text == state.AmountText);
            }

            if (scene.Qr is { Bounds: var code })
            {
                Assert.True(code.X >= 0 && code.Y >= 0 && code.Right <= width && code.Bottom <= height, $"code outside at {width}×{height}");
            }

            foreach (var text in scene.Texts)
            {
                Assert.True(text.Bounds.X >= 0 && text.Bounds.Y >= 0, $"{text.Text} starts outside at {width}×{height}");
                Assert.True(text.Bounds.Right <= width && text.Bounds.Bottom <= height, $"{text.Text} ends outside at {width}×{height}");
                Assert.True(text.MinFontSize <= text.FontSize);
                Assert.Equal(0, (text.FontSize * 2) % 1); // half points
            }

            for (var i = 0; i < scene.Texts.Count; i++)
            {
                for (var j = i + 1; j < scene.Texts.Count; j++)
                {
                    var a = scene.Texts[i].Bounds;
                    var b = scene.Texts[j].Bounds;
                    var overlap = a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;
                    Assert.False(overlap, $"'{scene.Texts[i].Text}' overlaps '{scene.Texts[j].Text}' at {width}×{height} ({state.Mode})");
                }
            }
        }
    }
}
