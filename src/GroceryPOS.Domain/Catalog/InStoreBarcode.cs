using System.Globalization;
using GroceryPOS.Domain.Common;

namespace GroceryPOS.Domain.Catalog;

/// <summary>
/// In-store EAN-13 codes for goods without a manufacturer barcode (bulk goods, home-made items, products whose
/// label is missing). GS1 keeps prefixes 20–29 for restricted in-store circulation, so they never clash with a real
/// manufacturer code. The store hands out <c>20</c> + a 10-digit sequence + check digit (first code
/// <c>2000000000015</c>); 21–29 are left free for scale labels and codes typed by hand.
/// Codes are never reused: the next one follows the highest <c>20…</c> code already on a product or pack unit.
/// </summary>
public static class InStoreBarcode
{
    public const string Prefix = "20";

    public const long MaxSequence = 9_999_999_999;

    /// <summary>True for any valid EAN-13 in the restricted-circulation range 20–29 (ours or typed by hand).</summary>
    public static bool IsRestrictedCirculation(string? code) =>
        code is { Length: 13 } && code[0] == '2' && Barcode.HasValidCheckDigit(code);

    /// <summary>The code for <paramref name="sequence"/> (1 … <see cref="MaxSequence"/>).</summary>
    public static string Create(long sequence)
    {
        if (sequence is < 1 or > MaxSequence)
        {
            throw new ArgumentOutOfRangeException(nameof(sequence), sequence, "In-store barcode sequence must be 1 … 9 999 999 999.");
        }

        var body = Prefix + sequence.ToString("D10", CultureInfo.InvariantCulture);
        return body + Barcode.CheckDigit(body);
    }

    /// <summary>The sequence number of one of our codes (<c>20</c> + 10 digits + valid check digit), else null.</summary>
    public static long? SequenceOf(string? code)
    {
        if (code is not { Length: 13 } || !code.StartsWith(Prefix, StringComparison.Ordinal) || !Barcode.HasValidCheckDigit(code))
        {
            return null;
        }

        var sequence = long.Parse(code.AsSpan(2, 10), NumberStyles.None, CultureInfo.InvariantCulture);
        return sequence == 0 ? null : sequence;
    }

    /// <summary>
    /// The next <paramref name="count"/> free codes after the highest of ours among <paramref name="existing"/>
    /// (every product and pack-unit barcode in the store).
    /// </summary>
    public static IReadOnlyList<string> Next(IEnumerable<string?> existing, int count = 1)
    {
        ArgumentNullException.ThrowIfNull(existing);
        if (count < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(count), count, "At least one code must be requested.");
        }

        var highest = existing.Select(SequenceOf).Max() ?? 0;
        if (highest > MaxSequence - count)
        {
            throw new DomainException("barcode.in_store_exhausted", "Đã hết dải mã vạch nội bộ (20…). Hãy nhập mã vạch thủ công.");
        }

        return Enumerable.Range(1, count).Select(i => Create(highest + i)).ToList();
    }
}
