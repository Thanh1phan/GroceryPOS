using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Common;

namespace GroceryPOS.Domain.Tests;

public class InStoreBarcodeTests
{
    [Theory]
    [InlineData("590123412345", '7')]
    [InlineData("893467312345", '7')]
    [InlineData("200000000001", '5')]
    [InlineData("9638507", '4')]
    [InlineData("03600029145", '2')]
    public void CheckDigit_matches_GS1(string digits, char expected) =>
        Assert.Equal(expected, Barcode.CheckDigit(digits));

    [Theory]
    [InlineData("")]
    [InlineData("12A4")]
    public void CheckDigit_refuses_non_digits(string digits) =>
        Assert.Throws<ArgumentException>(() => Barcode.CheckDigit(digits));

    [Fact]
    public void Create_builds_prefix_20_sequence_and_check_digit()
    {
        Assert.Equal("2000000000015", InStoreBarcode.Create(1));
        var code = InStoreBarcode.Create(1234);
        Assert.StartsWith("200000001234", code);
        Assert.True(Barcode.IsValid(code));
        Assert.True(Barcode.HasValidCheckDigit(InStoreBarcode.Create(InStoreBarcode.MaxSequence)));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(10_000_000_000L)]
    public void Create_refuses_out_of_range_sequences(long sequence) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => InStoreBarcode.Create(sequence));

    [Theory]
    [InlineData("2000000000015", 1L)]
    [InlineData("2000000012344", null)]   // wrong check digit
    [InlineData("2100000000012", null)]   // restricted range but not our prefix (scale labels, hand-typed)
    [InlineData("8934673123457", null)]   // manufacturer code
    [InlineData("2000000000008", null)]   // sequence 0 is never handed out
    [InlineData("20000000001", null)]
    [InlineData(null, null)]
    public void SequenceOf_reads_only_our_codes(string? code, long? expected) =>
        Assert.Equal(expected, InStoreBarcode.SequenceOf(code));

    [Fact]
    public void Next_follows_the_highest_of_our_codes_and_never_reuses_gaps()
    {
        Assert.Equal(["2000000000015"], InStoreBarcode.Next([]));
        Assert.Equal(["2000000000015"], InStoreBarcode.Next([null, "8934673123457", "NOIBO-1", "2100000000012"]));

        var existing = new[] { InStoreBarcode.Create(1), InStoreBarcode.Create(7), InStoreBarcode.Create(3) };
        Assert.Equal([InStoreBarcode.Create(8), InStoreBarcode.Create(9), InStoreBarcode.Create(10)], InStoreBarcode.Next(existing, 3));
    }

    [Fact]
    public void Next_refuses_when_the_range_is_used_up()
    {
        Assert.Equal([InStoreBarcode.Create(InStoreBarcode.MaxSequence)], InStoreBarcode.Next([InStoreBarcode.Create(InStoreBarcode.MaxSequence - 1)]));
        var full = Assert.Throws<DomainException>(() => InStoreBarcode.Next([InStoreBarcode.Create(InStoreBarcode.MaxSequence)]));
        Assert.Equal("barcode.in_store_exhausted", full.Code);
        Assert.Throws<DomainException>(() => InStoreBarcode.Next([InStoreBarcode.Create(InStoreBarcode.MaxSequence - 1)], 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => InStoreBarcode.Next([], 0));
    }

    [Theory]
    [InlineData("2000000000015", true)]
    [InlineData("2912345678906", true)]
    [InlineData("2912345678900", false)]
    [InlineData("8934673123457", false)]
    [InlineData("20000000", false)]
    public void IsRestrictedCirculation_covers_prefixes_20_to_29(string code, bool expected) =>
        Assert.Equal(expected, InStoreBarcode.IsRestrictedCirculation(code));

    [Fact]
    public void An_in_store_code_is_a_valid_product_barcode()
    {
        var product = new Product("GAO01", "Gạo ST25 (xá)", 1, "kg", 25_000, 32_000);
        product.SetBarcode(InStoreBarcode.Create(42));
        Assert.Equal(InStoreBarcode.Create(42), product.Barcode);
    }
}
