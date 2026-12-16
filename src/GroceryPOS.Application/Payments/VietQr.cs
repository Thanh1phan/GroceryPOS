using System.Globalization;
using System.Text;
using GroceryPOS.Application.Common;

namespace GroceryPOS.Application.Payments;

/// <summary>
/// Builds the text inside a VietQR code (NAPAS 247 transfer to an account, EMVCo merchant-presented format):
/// tag-length-value fields closed by a CRC-16.
/// </summary>
public static class VietQr
{
    public const int MinAccountLength = 6;
    public const int MaxAccountLength = 19;

    /// <summary>Longest transfer content every bank app keeps.</summary>
    public const int MaxContentLength = 25;

    private const string NapasAid = "A000000727";
    private const string TransferToAccount = "QRIBFTTA";

    /// <param name="amount">Whole đồng; null leaves the amount for the customer to type.</param>
    /// <param name="content">Nội dung chuyển khoản; cleaned with <see cref="CleanContent"/>.</param>
    public static string BuildPayload(string bankBin, string accountNumber, decimal? amount = null, string? content = null)
    {
        if (bankBin is not { Length: 6 } || !bankBin.All(char.IsAsciiDigit))
        {
            throw new ArgumentException("A bank BIN has six digits.", nameof(bankBin));
        }

        if (!IsValidAccount(accountNumber))
        {
            throw new ArgumentException("Invalid account number.", nameof(accountNumber));
        }

        if (amount is { } a && (a <= 0 || a != decimal.Truncate(a)))
        {
            throw new ArgumentOutOfRangeException(nameof(amount), amount, "The amount must be whole đồng above zero.");
        }

        var builder = new StringBuilder()
            .Append(Field("00", "01"))
            .Append(Field("01", amount is null ? "11" : "12")) // static / one-time code
            .Append(Field("38",
                Field("00", NapasAid) +
                Field("01", Field("00", bankBin) + Field("01", accountNumber)) +
                Field("02", TransferToAccount)))
            .Append(Field("53", "704"));
        if (amount is { } value)
        {
            builder.Append(Field("54", value.ToString("0", CultureInfo.InvariantCulture)));
        }

        builder.Append(Field("58", "VN"));
        var cleaned = CleanContent(content);
        if (cleaned.Length > 0)
        {
            builder.Append(Field("62", Field("08", cleaned)));
        }

        builder.Append("6304"); // the CRC covers its own tag and length
        return builder.Append(Crc16(builder.ToString()).ToString("X4", CultureInfo.InvariantCulture)).ToString();
    }

    public static bool IsValidAccount(string? accountNumber) =>
        accountNumber is { Length: >= MinAccountLength and <= MaxAccountLength } && accountNumber.All(char.IsAsciiLetterOrDigit);

    /// <summary>"0071 000.123-456" → "0071000123456"; blank → null.</summary>
    public static string? NormalizeAccount(string? accountNumber)
    {
        var text = string.Concat((accountNumber ?? string.Empty).Where(c => !char.IsWhiteSpace(c) && c is not ('.' or '-'))).ToUpperInvariant();
        return text.Length == 0 ? null : text;
    }

    /// <summary>Account holder the way banks print it: "Nguyễn Thị Ba" → "NGUYEN THI BA"; blank → null.</summary>
    public static string? NormalizeHolder(string? name)
    {
        var text = SearchText.Fold(name).ToUpperInvariant();
        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// Transfer content banks accept: no accents, only letters, digits and single spaces, at most
    /// <see cref="MaxContentLength"/> characters. Dashes are dropped ("HD261216-0001" → "HD2612160001").
    /// </summary>
    public static string CleanContent(string? content)
    {
        var builder = new StringBuilder();
        foreach (var c in SearchText.Fold(content).ToUpperInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                builder.Append(c);
            }
            else if (c != '-' && builder.Length > 0 && builder[^1] != ' ')
            {
                builder.Append(' ');
            }
        }

        var text = builder.ToString();
        return (text.Length > MaxContentLength ? text[..MaxContentLength] : text).Trim();
    }

    /// <summary>CRC-16/CCITT-FALSE (polynomial 0x1021, initial 0xFFFF), as EMVCo asks for.</summary>
    internal static ushort Crc16(string text)
    {
        ushort crc = 0xFFFF;
        foreach (var b in Encoding.ASCII.GetBytes(text))
        {
            crc ^= (ushort)(b << 8);
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
            }
        }

        return crc;
    }

    private static string Field(string tag, string value) =>
        tag + value.Length.ToString("00", CultureInfo.InvariantCulture) + value;
}
