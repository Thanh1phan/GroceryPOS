using GroceryPOS.Domain.Catalog;

namespace GroceryPOS.Application.Catalog.Labels;

/// <summary>
/// The bars of an EAN-13 or EAN-8 barcode as modules (true = black), ready to be painted at any size. Other codes
/// (UPC-A, internal letters/digits) are not encoded: a label for them shows the price and the code as text only.
/// </summary>
public sealed class EanSymbol
{
    private static readonly string[] LeftOdd = ["0001101", "0011001", "0010011", "0111101", "0100011", "0110001", "0101111", "0111011", "0110111", "0001011"];
    private static readonly string[] LeftEven = ["0100111", "0110011", "0011011", "0100001", "0011101", "0111001", "0000101", "0010001", "0001001", "0010111"];
    private static readonly string[] Right = ["1110010", "1100110", "1101100", "1000010", "1011100", "1001110", "1010000", "1000100", "1001000", "1110100"];

    /// <summary>Odd (L) / even (G) parity of the six left digits, chosen by the first digit of an EAN-13.</summary>
    private static readonly string[] Parity = ["LLLLLL", "LLGLGG", "LLGGLG", "LLGGGL", "LGLLGG", "LGGLLG", "LGGGLL", "LGLGLG", "LGLGGL", "LGGLGL"];

    /// <summary>Quiet zone on each side, in modules (EAN-13: 11 left / 7 right; both kept at 11 so labels centre).</summary>
    public const int QuietZone = 11;

    private readonly bool[] _modules;
    private readonly bool[] _guards;

    private EanSymbol(string code, bool[] modules, bool[] guards)
    {
        Code = code;
        _modules = modules;
        _guards = guards;
    }

    public string Code { get; }

    /// <summary>95 for EAN-13, 67 for EAN-8 (quiet zones not included).</summary>
    public int Width => _modules.Length;

    public bool IsEan13 => Code.Length == 13;

    public bool this[int module] => _modules[module];

    /// <summary>True for the start, centre and end guard modules, drawn taller than the data bars.</summary>
    public bool IsGuard(int module) => _guards[module];

    /// <summary>The module pattern as "1010…" (tests and diagnostics).</summary>
    public string Pattern => string.Concat(_modules.Select(m => m ? '1' : '0'));

    /// <summary>Human-readable text under the bars: EAN-13 "8 934673 123457" (first digit outside), EAN-8 "9638 5074".</summary>
    public (string Lead, string Left, string Right) Text =>
        IsEan13 ? (Code[..1], Code[1..7], Code[7..]) : (string.Empty, Code[..4], Code[4..]);

    /// <summary>Black runs (start module, length) from left to right.</summary>
    public IEnumerable<(int Start, int Length)> Bars()
    {
        var i = 0;
        while (i < _modules.Length)
        {
            if (!_modules[i])
            {
                i++;
                continue;
            }

            var start = i;
            while (i < _modules.Length && _modules[i])
            {
                i++;
            }

            yield return (start, i - start);
        }
    }

    /// <summary>The symbol for a valid EAN-13 / EAN-8 code, otherwise null.</summary>
    public static EanSymbol? TryEncode(string? code)
    {
        var normalized = Barcode.Normalize(code);
        if (normalized is null || normalized.Length is not (13 or 8) || !Barcode.HasValidCheckDigit(normalized))
        {
            return null;
        }

        var digits = normalized.Select(c => c - '0').ToArray();
        var bits = new List<char>(95);
        var guards = new List<bool>(95);

        void Add(string pattern, bool guard)
        {
            bits.AddRange(pattern);
            guards.AddRange(Enumerable.Repeat(guard, pattern.Length));
        }

        Add("101", guard: true);
        if (digits.Length == 13)
        {
            var parity = Parity[digits[0]];
            for (var i = 1; i <= 6; i++)
            {
                Add(parity[i - 1] == 'L' ? LeftOdd[digits[i]] : LeftEven[digits[i]], guard: false);
            }

            Add("01010", guard: true);
            for (var i = 7; i <= 12; i++)
            {
                Add(Right[digits[i]], guard: false);
            }
        }
        else
        {
            for (var i = 0; i < 4; i++)
            {
                Add(LeftOdd[digits[i]], guard: false);
            }

            Add("01010", guard: true);
            for (var i = 4; i < 8; i++)
            {
                Add(Right[digits[i]], guard: false);
            }
        }

        Add("101", guard: true);
        return new EanSymbol(normalized, bits.Select(b => b == '1').ToArray(), guards.ToArray());
    }
}
