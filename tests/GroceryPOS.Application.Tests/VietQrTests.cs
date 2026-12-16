using GroceryPOS.Application.Common;
using GroceryPOS.Application.Payments;
using GroceryPOS.Application.Settings;
using GroceryPOS.Application.Validation;

namespace GroceryPOS.Application.Tests;

public class VietQrTests
{
    private static readonly StoreProfile Store = new()
    {
        BankBin = "970436",
        BankAccountNumber = "0071000123456",
        BankAccountName = "NGUYEN THI BA",
    };

    [Fact]
    public void Crc_matches_the_published_check_value_and_the_napas_sample()
    {
        Assert.Equal(0x29B1, VietQr.Crc16("123456789")); // CRC-16/CCITT-FALSE check value

        // Dynamic transfer-to-account example of the NAPAS VietQR specification.
        const string sample = "00020101021238570010A00000072701270006970403011300110123456780208QRIBFTTA" +
            "530370454061800005802VN62340107NPS68690819thanh toan don hang6304";
        Assert.Equal(0x2E2E, VietQr.Crc16(sample));
    }

    [Fact]
    public void Payload_has_the_fields_of_the_napas_sample()
    {
        var payload = VietQr.BuildPayload("970403", "001101234567", 180_000, "thanh toan don hang");

        Assert.StartsWith(
            "00020101021238560010A0000007270126000697040301120011012345670208QRIBFTTA" +
            "530370454061800005802VN62230819THANH TOAN DON HANG6304",
            payload,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Without_an_amount_the_code_is_static_and_has_no_amount_or_content()
    {
        var payload = VietQr.BuildPayload("970436", "0071000123456");

        Assert.StartsWith("000201010211", payload, StringComparison.Ordinal);
        Assert.Contains("53037045802VN6304", payload);
    }

    [Theory]
    [InlineData("TRA NO HD261216-0001", "TRA NO HD2612160001")]
    [InlineData("  Trả nợ: cô Ba! ", "TRA NO CO BA")]
    [InlineData("123456789 123456789 123456789", "123456789 123456789 12345")]
    [InlineData("–", "")]
    [InlineData(null, "")]
    public void Content_is_reduced_to_what_banks_accept(string? content, string expected) =>
        Assert.Equal(expected, VietQr.CleanContent(content));

    [Theory]
    [InlineData("97043", "0071000123456", 1000)]
    [InlineData("970436", "12345", 1000)]
    [InlineData("970436", "0071 000", 1000)]
    [InlineData("970436", "0071000123456", 0)]
    [InlineData("970436", "0071000123456", 1000.5)]
    public void Wrong_input_never_becomes_a_code(string bin, string account, decimal amount) =>
        Assert.ThrowsAny<ArgumentException>(() => VietQr.BuildPayload(bin, account, amount));

    [Fact]
    public void Banks_have_unique_six_digit_bins()
    {
        Assert.Equal(VietQrBanks.All.Count, VietQrBanks.All.Select(b => b.Bin).Distinct().Count());
        Assert.All(VietQrBanks.All, b => Assert.Matches("^[0-9]{6}$", b.Bin));
        Assert.Equal("Vietcombank", VietQrBanks.Find(" 970436 ")!.Name);
        Assert.Null(VietQrBanks.Find("999999"));
        Assert.Null(VietQrBanks.Find(""));
    }

    [Fact]
    public void A_transfer_needs_a_complete_account()
    {
        var transfer = TransferQr.For(Store, 87_000, "TT261216")!;

        Assert.Equal("Vietcombank", transfer.BankName);
        Assert.Equal("87.000 ₫", transfer.AmountText);
        Assert.Equal(VietQr.BuildPayload("970436", "0071000123456", 87_000, "TT261216"), transfer.Payload);
        Assert.Null(TransferQr.For(StoreProfile.Default, 87_000));
        Assert.Null(TransferQr.For(Store with { BankBin = "123456" }, 87_000));
        Assert.Null(TransferQr.For(Store with { BankAccountNumber = "12" }, 87_000));
        Assert.Null(TransferQr.For(Store, 0));
    }

    [Fact]
    public void Matrix_has_a_blank_border_and_runs_cover_exactly_the_dark_squares()
    {
        var code = QrMatrix.Encode(TransferQr.For(Store, 87_000, "TT261216")!.Payload);

        for (var i = 0; i < code.Size; i++)
        {
            for (var border = 0; border < 4; border++)
            {
                Assert.False(code.IsDark(i, border) || code.IsDark(border, i));
            }
        }

        var dark = 0;
        for (var y = 0; y < code.Size; y++)
        {
            for (var x = 0; x < code.Size; x++)
            {
                dark += code.IsDark(x, y) ? 1 : 0;
            }
        }

        Assert.True(code.IsDark(4, 4)); // corner of the finder pattern
        Assert.Equal(dark, code.Runs().Sum(r => r.Length));
        Assert.All(code.Runs(), r => Assert.True(code.IsDark(r.X, r.Y) && code.IsDark(r.X + r.Length - 1, r.Y)));
    }

    [Fact]
    public void Account_settings_are_normalized_stored_and_described()
    {
        var settings = new StoreSettings { BankBin = "970436", BankAccountNumber = " 0071 000.123-456 ", BankAccountName = " Nguyễn Thị  Ba " }.Normalize();

        Assert.Equal("0071000123456", settings.BankAccountNumber);
        Assert.Equal("NGUYEN THI BA", settings.BankAccountName);
        Assert.Equal(settings, StoreSettingsCodec.Read(StoreSettingsCodec.ToValues(settings), new StoreSettings()));
        Assert.Equal(
            "Ngân hàng nhận chuyển khoản: (không dùng) → Vietcombank",
            StoreSettingsCodec.Diff(new StoreSettings(), settings)[0].ToString());
        Assert.Equal("970436", settings.ApplyTo(StoreProfile.Default).BankBin);

        var rejected = new List<string>();
        StoreSettingsCodec.Read(new Dictionary<string, string> { [StoreSettingsCodec.Keys.BankBin] = "111111" }, new StoreSettings(), rejected);
        Assert.Equal([StoreSettingsCodec.Keys.BankBin], rejected);
    }

    [Fact]
    public void Account_settings_are_all_or_nothing()
    {
        IReadOnlyDictionary<string, string[]> Errors(StoreSettings s) => new StoreSettingsValidator().Validate(s.Normalize()).ToFieldErrors();

        Assert.Empty(Errors(new StoreSettings()));
        Assert.Empty(Errors(new StoreSettings { BankBin = "970436", BankAccountNumber = "0071000123456", BankAccountName = "Ba" }));
        Assert.Equal(
            new[] { nameof(StoreSettings.BankAccountName), nameof(StoreSettings.BankAccountNumber) },
            Errors(new StoreSettings { BankBin = "970436" }).Keys.Order());
        Assert.Equal([nameof(StoreSettings.BankBin)], Errors(new StoreSettings { BankAccountNumber = "0071000123456", BankAccountName = "Ba" }).Keys);
        Assert.Contains(nameof(StoreSettings.BankAccountNumber), Errors(new StoreSettings { BankBin = "970436", BankAccountNumber = "12/34567", BankAccountName = "Ba" }).Keys);
    }
}
