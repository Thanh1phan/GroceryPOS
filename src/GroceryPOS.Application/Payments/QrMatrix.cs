using QRCoder;

namespace GroceryPOS.Application.Payments;

/// <summary>
/// The black and white squares of a QR code, with the blank border scanners need already included, so a view only
/// fills squares (on white, whatever the theme).
/// </summary>
public sealed class QrMatrix
{
    private readonly bool[,] _dark;

    private QrMatrix(bool[,] dark)
    {
        _dark = dark;
    }

    /// <summary>Squares per side, border included.</summary>
    public int Size => _dark.GetLength(0);

    public bool IsDark(int x, int y) => _dark[y, x];

    /// <summary>Horizontal runs of dark squares: fewer shapes to draw, and no hairlines between neighbours.</summary>
    public IEnumerable<(int X, int Y, int Length)> Runs()
    {
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                if (!IsDark(x, y))
                {
                    continue;
                }

                var start = x;
                while (x < Size && IsDark(x, y))
                {
                    x++;
                }

                yield return (start, y, x - start);
            }
        }
    }

    public static QrMatrix Encode(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        using var data = QRCodeGenerator.GenerateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var size = data.ModuleMatrix.Count;
        var dark = new bool[size, size];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                dark[y, x] = data.ModuleMatrix[y][x];
            }
        }

        return new QrMatrix(dark);
    }
}
