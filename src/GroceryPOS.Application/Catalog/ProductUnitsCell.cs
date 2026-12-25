using System.Globalization;
using System.Text.RegularExpressions;
using GroceryPOS.Application.Common;
using GroceryPOS.Domain.Catalog;

namespace GroceryPOS.Application.Catalog;

/// <summary>
/// The "Đơn vị quy đổi" cell of the product Excel sheet: <c>lốc:6:88000; thùng:24:340000:8934588012341</c> –
/// name : how many base units : selling price of the whole pack [: barcode of the pack], packs separated by ";"
/// (or a line break). A blank cell keeps the product's packs as they are; <see cref="ClearMarker"/> removes them all.
/// Pure: checks everything <see cref="Product.SetUnits"/> would refuse, so a bad cell fails its row before anything
/// of that row is written.
/// </summary>
public static partial class ProductUnitsCell
{
    /// <summary>Typed alone in the cell, removes every pack (the product is then sold in its base unit only).</summary>
    public const string ClearMarker = "-";

    public const string Example = "lốc:6:88000; thùng:24:340000:8934588012341";

    /// <summary>The cell text for a product's packs, smallest first; empty when it has none.</summary>
    public static string Format(IEnumerable<ProductUnitInput> units)
    {
        ArgumentNullException.ThrowIfNull(units);
        return string.Join("; ", units.OrderBy(u => u.Factor).Select(u =>
            string.Join(':', new[]
            {
                u.Name.Trim(),
                u.Factor.ToString(CultureInfo.InvariantCulture),
                u.SellPrice.ToString("0", CultureInfo.InvariantCulture),
                Barcode.Normalize(u.Barcode) ?? string.Empty,
            }).TrimEnd(':')));
    }

    /// <summary>
    /// Reads a non-blank cell for a product whose base unit is <paramref name="baseUnit"/> and whose own barcode is
    /// <paramref name="productBarcode"/>. Prices are whole đồng: <c>340000</c>, <c>340.000</c>, <c>340,000</c> or
    /// <c>340k</c>; a decimal price ("12,5") is refused rather than guessed.
    /// </summary>
    public static Result<IReadOnlyList<ProductUnitInput>> Parse(string text, string baseUnit, string? productBarcode)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return Error.Validation("Ô đơn vị quy đổi trống.");
        }

        if (trimmed == ClearMarker)
        {
            return Result.Success<IReadOnlyList<ProductUnitInput>>(Array.Empty<ProductUnitInput>());
        }

        var units = new List<ProductUnitInput>();
        var segments = trimmed.Split([';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var segment in segments)
        {
            var parts = segment.Split(':', StringSplitOptions.TrimEntries);
            if (parts.Length is < 3 or > 4)
            {
                return Fail($"\"{segment}\" phải có dạng tên:số lượng:giá bán[:mã vạch], ví dụ thùng:24:340000.");
            }

            var name = parts[0];
            if (name.Length == 0)
            {
                return Fail($"\"{segment}\" thiếu tên đơn vị.");
            }

            if (name.Length > ProductUnit.NameMaxLength)
            {
                return Fail($"Tên \"{name}\" dài quá {ProductUnit.NameMaxLength} ký tự.");
            }

            if (ProductUnit.SameName(name, baseUnit))
            {
                return Fail($"\"{name}\" đã là đơn vị tính của sản phẩm.");
            }

            if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var factor)
                || factor < 2 || factor > ProductUnit.MaxFactor)
            {
                return Fail($"Số lượng quy đổi của \"{name}\" phải là số nguyên từ 2 đến {ProductUnit.MaxFactor} (đang là \"{parts[1]}\").");
            }

            if (!TryParseVnd(parts[2], out var price))
            {
                return Fail($"Giá bán của \"{name}\" không hợp lệ (\"{parts[2]}\") – ghi số đồng, ví dụ 340000 hoặc 340.000.");
            }

            if (price <= 0)
            {
                return Fail($"Giá bán của \"{name}\" phải lớn hơn 0.");
            }

            var barcode = parts.Length == 4 ? Barcode.Normalize(parts[3]) : null;
            if (barcode is not null && !Barcode.IsValid(barcode))
            {
                return Fail($"Mã vạch \"{barcode}\" của \"{name}\" không hợp lệ.");
            }

            if (barcode is not null && barcode == Barcode.Normalize(productBarcode))
            {
                return Fail($"Mã vạch \"{barcode}\" của \"{name}\" trùng mã vạch của sản phẩm.");
            }

            if (units.Any(u => ProductUnit.SameName(u.Name, name)))
            {
                return Fail($"Đơn vị \"{name}\" bị ghi hai lần.");
            }

            if (units.FirstOrDefault(u => u.Factor == factor) is { } sameFactor)
            {
                return Fail($"\"{sameFactor.Name}\" và \"{name}\" cùng bằng {factor} {baseUnit}.");
            }

            if (barcode is not null && units.Any(u => u.Barcode == barcode))
            {
                return Fail($"Mã vạch \"{barcode}\" bị dùng cho hai đơn vị.");
            }

            units.Add(new ProductUnitInput(name, factor, price, barcode));
        }

        if (units.Count == 0)
        {
            return Fail($"Không đọc được đơn vị nào – ghi theo mẫu {Example}, hoặc \"{ClearMarker}\" để bỏ hết.");
        }

        if (units.Count > Product.MaxUnits)
        {
            return Fail($"Mỗi sản phẩm có tối đa {Product.MaxUnits} đơn vị quy đổi (đang ghi {units.Count}).");
        }

        return Result.Success<IReadOnlyList<ProductUnitInput>>(units.OrderBy(u => u.Factor).ToList());
    }

    /// <summary>True when the packs differ from <paramref name="before"/> (names compared like the domain does).</summary>
    public static bool Differs(IReadOnlyList<ProductUnitInput> units, IEnumerable<ProductUnitInput> before)
    {
        var old = before.OrderBy(u => u.Factor).ToList();
        return units.Count != old.Count || units.OrderBy(u => u.Factor).Zip(old).Any(p =>
            !ProductUnit.SameName(p.First.Name, p.Second.Name)
            || p.First.Factor != p.Second.Factor
            || p.First.SellPrice != p.Second.SellPrice
            || Barcode.Normalize(p.First.Barcode) != Barcode.Normalize(p.Second.Barcode));
    }

    /// <summary>
    /// True when saving <paramref name="units"/> sets a selling price (a new pack, or a pack whose size or price
    /// changed), which needs <c>prices.change</c> – the same rule as the Đơn vị quy đổi dialog.
    /// </summary>
    public static bool SetsPrice(IEnumerable<ProductUnitInput> units, IEnumerable<ProductUnitInput> before)
    {
        var old = before.ToList();
        return units.Any(u => old.FirstOrDefault(b => ProductUnit.SameName(b.Name, u.Name)) is not { } match
            || match.Factor != u.Factor
            || match.SellPrice != u.SellPrice);
    }

    /// <summary>
    /// The note for packs just set from the sheet that sell at or below cost or dearer than their pieces bought one by
    /// one (what the Đơn vị quy đổi dialog asks about before saving); null when every pack looks sensible.
    /// </summary>
    public static string? Warning(IEnumerable<ProductUnitInput> units, string baseUnit, decimal sellPrice, decimal costPrice)
    {
        ArgumentNullException.ThrowIfNull(units);
        var notes = new List<string>();
        foreach (var unit in units.OrderBy(u => u.Factor))
        {
            var pieces = unit.Factor.ToString("#,0", Formatting.Vnd.Culture);
            if (costPrice > 0 && unit.SellPrice <= costPrice * unit.Factor)
            {
                notes.Add($"{unit.Name} {Formatting.Vnd.Format(unit.SellPrice)} không có lãi (giá vốn {pieces} {baseUnit} là {Formatting.Vnd.Format(costPrice * unit.Factor)})");
            }
            else if (sellPrice > 0 && unit.SellPrice > sellPrice * unit.Factor)
            {
                notes.Add($"{unit.Name} {Formatting.Vnd.Format(unit.SellPrice)} đắt hơn mua lẻ ({pieces} {baseUnit} chỉ {Formatting.Vnd.Format(sellPrice * unit.Factor)})");
            }
        }

        return notes.Count == 0 ? null : $"Đã lưu đơn vị quy đổi, nhưng xem lại giá: {string.Join("; ", notes)}.";
    }

    private static bool TryParseVnd(string text, out decimal value)
    {
        value = 0;
        var s = text.Replace(" ", string.Empty).Replace("\u00a0", string.Empty).Replace("₫", string.Empty).Replace("đ", string.Empty);
        var thousands = false;
        if (s.EndsWith('k') || s.EndsWith('K'))
        {
            thousands = true;
            s = s[..^1];
        }

        if (!VndPattern().IsMatch(s))
        {
            return false;
        }

        if (!decimal.TryParse(s.Replace(".", string.Empty).Replace(",", string.Empty), NumberStyles.None, CultureInfo.InvariantCulture, out value))
        {
            return false;
        }

        if (thousands)
        {
            value *= 1000;
        }

        return value <= 1_000_000_000_000m;
    }

    /// <summary>Whole number, optionally grouped by thousands with "." or "," (one kind of separator only).</summary>
    [GeneratedRegex(@"^(\d+|\d{1,3}(\.\d{3})+|\d{1,3}(,\d{3})+)$")]
    private static partial Regex VndPattern();

    private static Error Fail(string message) => Error.Validation("Đơn vị quy đổi: " + message);
}
