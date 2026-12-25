using GroceryPOS.Application.Catalog;

namespace GroceryPOS.Application.Tests;

public class ProductUnitsCellTests
{
    private static IReadOnlyList<ProductUnitInput> Ok(string text, string baseUnit = "lon", string? barcode = null)
    {
        var result = ProductUnitsCell.Parse(text, baseUnit, barcode);
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        return result.Value;
    }

    private static string Fails(string text, string baseUnit = "lon", string? barcode = null)
    {
        var result = ProductUnitsCell.Parse(text, baseUnit, barcode);
        Assert.True(result.IsFailure);
        Assert.Equal("validation", result.Error.Code);
        Assert.StartsWith("Đơn vị quy đổi: ", result.Error.Message);
        return result.Error.Message;
    }

    [Fact]
    public void Reads_the_roadmap_example_smallest_first()
    {
        var units = Ok("thùng:24:340000:8934588012341; lốc:6:88000");

        Assert.Equal(
            [new ProductUnitInput("lốc", 6, 88_000m, null), new ProductUnitInput("thùng", 24, 340_000m, "8934588012341")],
            units);
    }

    [Theory]
    [InlineData("thùng:24:340000", 340_000)]
    [InlineData("thùng:24:340.000", 340_000)]
    [InlineData("thùng:24:340,000", 340_000)]
    [InlineData("thùng:24:1.340.000", 1_340_000)]
    [InlineData("thùng:24:340k", 340_000)]
    [InlineData("thùng:24:340K", 340_000)]
    [InlineData("thùng:24:340.000 ₫", 340_000)]
    [InlineData("thùng:24:340 000", 340_000)]
    [InlineData(" thùng : 24 : 340000 ", 340_000)]
    public void Prices_are_whole_dong_in_the_usual_spellings(string text, int expected)
    {
        Assert.Equal(expected, Assert.Single(Ok(text)).SellPrice);
    }

    [Theory]
    [InlineData("thùng:24:12,5")]
    [InlineData("thùng:24:340.00")]
    [InlineData("thùng:24:3.40,000")]
    [InlineData("thùng:24:abc")]
    [InlineData("thùng:24:-340000")]
    [InlineData("thùng:24:")]
    public void A_decimal_or_unreadable_price_is_refused_not_guessed(string text)
    {
        Assert.Contains("Giá bán của \"thùng\" không hợp lệ", Fails(text));
    }

    [Theory]
    [InlineData("thùng:24:0")]
    [InlineData("thùng:24:0k")]
    public void A_pack_given_away_for_nothing_is_refused(string text)
    {
        Assert.Contains("phải lớn hơn 0", Fails(text));
    }

    [Theory]
    [InlineData("thùng:1:340000")]
    [InlineData("thùng:0:340000")]
    [InlineData("thùng:-24:340000")]
    [InlineData("thùng:24,5:340000")]
    [InlineData("thùng:10001:340000")]
    [InlineData("thùng:x:340000")]
    public void Factor_must_be_a_whole_number_from_2_to_10000(string text)
    {
        Assert.Contains("phải là số nguyên từ 2 đến 10000", Fails(text));
    }

    [Fact]
    public void Factor_limits_themselves_are_accepted()
    {
        Assert.Equal([2, 10_000], Ok("cặp:2:29000; kiện:10000:100000000").Select(u => u.Factor));
    }

    [Theory]
    [InlineData("thùng:24")]
    [InlineData("thùng")]
    [InlineData("thùng:24:340000:8934588012341:x")]
    public void Wrong_number_of_parts_shows_the_expected_shape(string text)
    {
        Assert.Contains("tên:số lượng:giá bán[:mã vạch]", Fails(text));
    }

    [Fact]
    public void Name_is_required_short_and_not_the_base_unit()
    {
        Assert.Contains("thiếu tên", Fails(":24:340000"));
        Assert.Contains("dài quá 20", Fails(new string('a', 21) + ":24:340000"));
        Assert.Contains("đã là đơn vị tính", Fails("LON:24:340000"));
    }

    [Fact]
    public void Same_name_or_same_size_twice_is_refused()
    {
        Assert.Contains("bị ghi hai lần", Fails("thùng:24:340000; Thùng:20:300000"));
        Assert.Contains("\"thùng\" và \"két\" cùng bằng 24 lon", Fails("thùng:24:340000; két:24:330000"));
    }

    [Fact]
    public void Barcodes_must_be_valid_and_distinct()
    {
        Assert.Contains("không hợp lệ", Fails("thùng:24:340000:8934588012345")); // wrong EAN-13 check digit
        Assert.Contains("bị dùng cho hai đơn vị", Fails("lốc:6:88000:LOC01; thùng:24:340000:LOC01"));
        Assert.Contains("trùng mã vạch của sản phẩm", Fails("thùng:24:340000:8934588012341", barcode: "8934588012341"));
    }

    [Fact]
    public void At_most_four_packs()
    {
        Assert.Equal(4, Ok("a:2:1; b:3:1; c:4:1; d:5:1").Count);
        Assert.Contains("tối đa 4", Fails("a:2:1; b:3:1; c:4:1; d:5:1; e:6:1"));
    }

    [Fact]
    public void Line_breaks_and_a_trailing_separator_are_fine()
    {
        Assert.Equal(2, Ok("lốc:6:88000;\nthùng:24:340000;").Count);
    }

    [Fact]
    public void The_clear_marker_removes_every_pack_but_a_stray_separator_does_not()
    {
        Assert.Empty(Ok(" - "));
        Assert.Contains("Không đọc được đơn vị nào", Fails(";"));
    }

    [Fact]
    public void Format_round_trips_through_parse()
    {
        IReadOnlyList<ProductUnitInput> units =
        [
            new("thùng", 24, 340_000m, "8934588012341"),
            new("lốc", 6, 88_000m),
        ];

        var text = ProductUnitsCell.Format(units);

        Assert.Equal("lốc:6:88000; thùng:24:340000:8934588012341", text);
        Assert.Equal(units.OrderBy(u => u.Factor), Ok(text));
        Assert.Equal(string.Empty, ProductUnitsCell.Format([]));
    }

    [Fact]
    public void Differs_ignores_order_case_and_blank_barcodes()
    {
        IReadOnlyList<ProductUnitInput> before = [new("thùng", 24, 340_000m, ""), new("lốc", 6, 88_000m)];

        Assert.False(ProductUnitsCell.Differs([new("Lốc", 6, 88_000m), new("thùng", 24, 340_000m)], before));
        Assert.True(ProductUnitsCell.Differs([new("lốc", 6, 88_000m)], before));
        Assert.True(ProductUnitsCell.Differs([new("lốc", 6, 88_000m), new("thùng", 24, 340_000m, "TH01")], before));
        Assert.True(ProductUnitsCell.Differs([new("lốc", 6, 87_000m), new("thùng", 24, 340_000m)], before));
    }

    [Fact]
    public void SetsPrice_for_a_new_pack_or_a_new_size_or_price_but_not_a_barcode_or_removal()
    {
        IReadOnlyList<ProductUnitInput> before = [new("thùng", 24, 340_000m)];

        Assert.False(ProductUnitsCell.SetsPrice([new("Thùng", 24, 340_000m, "TH01")], before));
        Assert.False(ProductUnitsCell.SetsPrice([], before));
        Assert.True(ProductUnitsCell.SetsPrice([new("thùng", 20, 340_000m)], before));
        Assert.True(ProductUnitsCell.SetsPrice([new("thùng", 24, 330_000m)], before));
        Assert.True(ProductUnitsCell.SetsPrice([new("thùng", 24, 340_000m), new("lốc", 6, 88_000m)], before));
    }

    [Fact]
    public void Warning_flags_packs_at_a_loss_or_dearer_than_singles()
    {
        // Can sells 15.000 ₫ and costs 12.500 ₫: a thùng of 24 costs 300.000 ₫ and sells 360.000 ₫ as singles.
        Assert.Null(ProductUnitsCell.Warning([new("thùng", 24, 340_000m)], "lon", 15_000m, 12_500m));

        var loss = ProductUnitsCell.Warning([new("thùng", 24, 300_000m)], "lon", 15_000m, 12_500m);
        Assert.Contains("thùng 300.000 ₫ không có lãi (giá vốn 24 lon là 300.000 ₫)", loss);

        var dear = ProductUnitsCell.Warning([new("lốc", 6, 91_000m)], "lon", 15_000m, 12_500m);
        Assert.Contains("lốc 91.000 ₫ đắt hơn mua lẻ (6 lon chỉ 90.000 ₫)", dear);

        // No cost recorded yet: only the comparison with singles applies.
        Assert.Null(ProductUnitsCell.Warning([new("thùng", 24, 1_000m)], "lon", 0m, 0m));
    }
}
