using GroceryPOS.Application.Catalog;

namespace GroceryPOS.Application.Tests;

public class PackPriceReviewTests
{
    private static readonly IReadOnlyList<ProductUnitInput> Packs = [new("thùng", 24, 340_000, "CASE"), new("lốc", 6, 88_000)];

    private static PackPriceReview? Review(decimal oldSell, decimal newSell, decimal cost = 12_500, IReadOnlyList<ProductUnitInput>? units = null) =>
        PackPriceReview.For("BIA01", "Bia Tiger", "lon", oldSell, newSell, cost, units ?? Packs);

    [Fact]
    public void No_review_when_the_price_did_not_change_or_there_are_no_packs()
    {
        Assert.Null(Review(15_000, 15_000));
        Assert.Null(Review(15_000, 16_000, units: []));
        Assert.Null(Review(15_000, 0));
    }

    [Fact]
    public void A_small_rise_keeps_the_packs_fine_and_says_so()
    {
        var review = Review(15_000, 16_000)!;

        Assert.False(review.NeedsAttention);
        Assert.Equal(PackPriceIssue.None, review.WorstIssue);
        Assert.Equal(["lốc", "thùng"], review.Packs.Select(p => p.Unit.Name));
        var caseCheck = review.Packs[1];
        Assert.Equal(11.5m, caseCheck.SavingPercent);
        Assert.Equal(5.6m, caseCheck.OldSavingPercent);
        Assert.Equal(14_167m, caseCheck.PerBaseUnit);
        Assert.Contains("rẻ hơn lẻ 11,5% (trước: rẻ hơn 5,6%)", caseCheck.Text);
        Assert.Contains("giữ nguyên, vẫn hợp lý", review.ShortText);
    }

    [Fact]
    public void A_price_cut_makes_packs_dearer_than_singles()
    {
        var review = Review(15_000, 14_000)!;

        Assert.True(review.NeedsAttention);
        Assert.All(review.Packs, p => Assert.Equal(PackPriceIssue.DearerThanSingles, p.Issue));
        Assert.Contains("mua lẻ 24 lon chỉ 336.000 ₫", review.Text);
        Assert.StartsWith("Giá bán lẻ 15.000 ₫ → 14.000 ₫ / lon.", review.Text);
        Assert.Equal("Giá lẻ 15.000 ₫ → 14.000 ₫: xem lại giá lốc (đắt hơn mua lẻ), thùng (đắt hơn mua lẻ) ở Đơn vị quy đổi.", review.ShortText);
    }

    [Fact]
    public void A_big_rise_flags_the_widened_gap_with_a_suggested_price()
    {
        var review = Review(15_000, 18_000)!;

        Assert.Equal(PackPriceIssue.GapWidened, review.WorstIssue);
        Assert.All(review.Packs, p => Assert.Equal(PackPriceIssue.GapWidened, p.Issue));
        Assert.Contains("gợi ý giữ mức giảm cũ: 408.000 ₫", review.Packs[1].Text);
        Assert.Contains("gợi ý giữ mức giảm cũ: 106.000 ₫", review.Packs[0].Text);
    }

    [Fact]
    public void A_pack_at_or_below_cost_is_the_worst_issue()
    {
        var review = Review(15_000, 15_500, cost: 14_500)!;

        Assert.Equal(PackPriceIssue.AtOrBelowCost, review.WorstIssue);
        Assert.Equal(PackPriceIssue.AtOrBelowCost, review.Packs.Single(p => p.Unit.Name == "thùng").Issue);
        Assert.Contains("không có lãi (giá vốn 348.000 ₫)", review.Text);
        Assert.StartsWith("Giá bán lẻ", review.Text);
        Assert.Contains("• 1 thùng", review.Text.Split('\n')[1]); // flagged packs listed first
    }

    [Fact]
    public void A_cut_never_counts_as_a_widened_gap()
    {
        // Saving shrinks when the base price drops; only a rise can widen the gap.
        var review = Review(20_000, 16_000, cost: 10_000, units: [new("thùng", 24, 300_000)])!;
        Assert.Equal(PackPriceIssue.None, review.WorstIssue);
    }

    [Fact]
    public void Built_from_the_units_dto()
    {
        var dto = new ProductUnitsDto(7, "BIA01", "Bia Tiger", "lon", 12_500, 14_000, Packs);
        var review = PackPriceReview.For(dto, oldSellPrice: 15_000)!;
        Assert.Equal("BIA01", review.ProductCode);
        Assert.Equal(PackPriceIssue.DearerThanSingles, review.WorstIssue);
        Assert.Null(PackPriceReview.For(dto, oldSellPrice: 14_000));
    }
}
