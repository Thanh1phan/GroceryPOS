using System.Globalization;

namespace GroceryPOS.Application.Inventory;

/// <summary>
/// Reads a hạn sử dụng typed the way it is printed on the pack: <c>15/01/2027</c>, <c>15/1/27</c>, <c>15-01-2027</c>,
/// <c>15.01.2027</c>, <c>150127</c> / <c>15012027</c>, or month and year only (<c>03/2027</c>, <c>3/27</c>) – which means
/// the last day of that month, as the manufacturer intends. Two-digit years are 20yy.
/// </summary>
public static class ExpiryDateText
{
    /// <summary>Message shown when <see cref="TryParse"/> fails.</summary>
    public const string Hint = "Hạn sử dụng không hợp lệ – nhập ngày/tháng/năm (15/01/2027) hoặc tháng/năm (03/2027).";

    /// <summary>Blank gives true with a null date (no expiry); text that is not a real date gives false.</summary>
    public static bool TryParse(string? text, out DateOnly? date)
    {
        date = null;
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return true;
        }

        string[] parts;
        if (trimmed.All(char.IsAsciiDigit))
        {
            parts = trimmed.Length switch
            {
                6 => [trimmed[..2], trimmed[2..4], trimmed[4..]],
                8 => [trimmed[..2], trimmed[2..4], trimmed[4..]],
                _ => [],
            };
        }
        else
        {
            parts = trimmed.Split(['/', '-', '.', ' '], StringSplitOptions.RemoveEmptyEntries);
        }

        if (parts.Length is < 2 or > 3 || parts.Any(p => !p.All(char.IsAsciiDigit) || p.Length > 4))
        {
            return false;
        }

        var numbers = parts.Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
        var yearText = parts[^1];
        if (yearText.Length is not (2 or 4))
        {
            return false;
        }

        var year = yearText.Length == 2 ? 2000 + numbers[^1] : numbers[^1];
        var month = numbers[^2];
        if (year is < 1 or > 9999 || month is < 1 or > 12)
        {
            return false;
        }

        var day = parts.Length == 3 ? numbers[0] : DateTime.DaysInMonth(year, month);
        if (day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return false;
        }

        date = new DateOnly(year, month, day);
        return true;
    }

    /// <summary>How the editor shows a stored date (blank for none).</summary>
    public static string Format(DateOnly? date) => date?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? string.Empty;
}
