using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Catalog;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Presentation.Mvp;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Presentation.Catalog;

/// <summary>One row of the Đơn vị quy đổi dialog as typed; a row left completely empty is ignored.</summary>
public sealed record ProductUnitRow(string Name, int Factor, decimal SellPrice, string Barcode)
{
    public static readonly ProductUnitRow Empty = new(string.Empty, 0, 0, string.Empty);

    public bool IsEmpty => string.IsNullOrWhiteSpace(Name) && Factor == 0 && SellPrice == 0 && string.IsNullOrWhiteSpace(Barcode);
}

public enum ProductUnitField
{
    Name,
    Factor,
    SellPrice,
    Barcode,
}

/// <summary>The Đơn vị quy đổi dialog as seen by its presenter.</summary>
public interface IProductUnitsView : IView
{
    /// <summary>The rows as typed, top to bottom (<see cref="ProductUnitsPresenter.RowCount"/> of them).</summary>
    IReadOnlyList<ProductUnitRow> Rows { get; }

    void FocusCell(int row, ProductUnitField field);
}

/// <summary>
/// Đơn vị quy đổi of one product: up to <see cref="RowCount"/> larger packs (lốc, thùng…) with how many base units each
/// holds, its own price and barcode. Shows what each pack works out to per base unit while typing, and asks before
/// saving a pack sold at or below cost or dearer than buying the pieces one by one.
/// </summary>
public sealed class ProductUnitsPresenter : Presenter<IProductUnitsView>
{
    public const int RowCount = Domain.Catalog.Product.MaxUnits;

    public ProductUnitsPresenter(IServiceScopeFactory scopeFactory, ICurrentUser currentUser)
        : base(scopeFactory)
    {
        ArgumentNullException.ThrowIfNull(currentUser);
        CanChangePrice = currentUser.HasPermission(Permissions.PricesChange);
    }

    public ProductUnitsDto Product { get; private set; } = new(0, string.Empty, string.Empty, string.Empty, 0, 0, []);

    /// <summary>Prices and factors are editable only with <c>prices.change</c>; names and barcodes always.</summary>
    public bool CanChangePrice { get; }

    public string Title => $"Đơn vị quy đổi – {Product.Code}";

    public string Header =>
        $"{Product.Name}\nĐơn vị tính: {Product.BaseUnit} · giá bán {Vnd.Format(Product.SellPrice)}. Tồn kho luôn tính theo {Product.BaseUnit}.";

    /// <summary>The saved units, padded with empty rows.</summary>
    public IReadOnlyList<ProductUnitRow> InitialRows => Product.Units
        .Select(u => new ProductUnitRow(u.Name, u.Factor, u.SellPrice, u.Barcode ?? string.Empty))
        .Concat(Enumerable.Repeat(ProductUnitRow.Empty, RowCount))
        .Take(RowCount)
        .ToList();

    public ProductUnitsPresenter For(ProductUnitsDto product)
    {
        Product = product ?? throw new ArgumentNullException(nameof(product));
        return this;
    }

    /// <summary>
    /// Live line under the rows, one per usable row: "1 thùng = 24 lon · 14.167 ₫/lon (rẻ hơn 5,6%) · lãi 40.000 ₫".
    /// Red when a pack sells at or below cost, amber when it costs more than its pieces.
    /// </summary>
    public (string Text, Tone Tone) Summary(IReadOnlyList<ProductUnitRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var lines = new List<string>();
        var tone = Tone.Muted;
        foreach (var row in rows.Where(r => !string.IsNullOrWhiteSpace(r.Name) && r.Factor >= 2))
        {
            var text = $"1 {row.Name.Trim()} = {row.Factor.ToString("#,0", Vnd.Culture)} {Product.BaseUnit}";
            if (row.SellPrice > 0)
            {
                var pieces = Product.SellPrice * row.Factor;
                text += $" · {Vnd.Format(Vnd.Round(row.SellPrice / row.Factor))}/{Product.BaseUnit}";
                if (pieces > 0 && row.SellPrice != pieces)
                {
                    var percent = Math.Abs(pieces - row.SellPrice) / pieces * 100;
                    text += $" ({(row.SellPrice < pieces ? "rẻ hơn" : "đắt hơn")} {percent.ToString("0.#", Vnd.Culture)}% so với mua lẻ)";
                }

                if (IsLoss(row))
                {
                    text += $" · không có lãi (giá vốn {Vnd.Format(Product.CostPrice * row.Factor)})";
                    tone = Tone.Danger;
                }
                else if (Product.CostPrice > 0)
                {
                    text += $" · lãi {Vnd.Format(row.SellPrice - (Product.CostPrice * row.Factor))}";
                }

                if (IsDearer(row) && tone != Tone.Danger)
                {
                    tone = Tone.Warning;
                }
            }

            lines.Add(text);
        }

        return lines.Count == 0
            ? ($"Ví dụ: thùng · 24 · giá cả thùng · mã vạch in trên thùng. Để trống dòng không dùng; xóa hết một dòng để bỏ đơn vị đó.", Tone.Muted)
            : (string.Join("\n", lines), tone);
    }

    /// <summary>Saves; returns the message for the error banner, "" when the user went back to fix a price, or null when saved.</summary>
    public async Task<string?> SaveAsync()
    {
        var rows = View.Rows;
        for (var i = 0; i < rows.Count; i++)
        {
            if (!rows[i].IsEmpty && FirstProblem(rows[i]) is { } problem)
            {
                View.FocusCell(i, problem.Field);
                return $"Dòng {i + 1}: {problem.Message}";
            }
        }

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.IsEmpty || IsUnchanged(row) || QuestionFor(row) is not { } question)
            {
                continue;
            }

            if (!View.Confirm($"{question}\nVẫn lưu giá này?", Title, "Vẫn lưu", danger: IsLoss(row)))
            {
                View.FocusCell(i, ProductUnitField.SellPrice);
                return string.Empty;
            }
        }

        var units = rows
            .Where(r => !r.IsEmpty)
            .Select(r => new ProductUnitInput(r.Name.Trim(), r.Factor, r.SellPrice, FormInput.Optional(r.Barcode)))
            .ToList();
        var saved = await UseAsync<IProductUnitService, Result<ProductUnitsDto>>(s => s.SaveAsync(Product.ProductId, units));
        return saved.IsFailure ? saved.Error.Message : null;
    }

    private static (ProductUnitField Field, string Message)? FirstProblem(ProductUnitRow row)
    {
        if (string.IsNullOrWhiteSpace(row.Name))
        {
            return (ProductUnitField.Name, "nhập tên đơn vị (vd: thùng).");
        }

        if (row.Factor is < 2 or > ProductUnit.MaxFactor)
        {
            return (ProductUnitField.Factor, $"số lượng quy đổi phải từ 2 đến {ProductUnit.MaxFactor.ToString("#,0", Vnd.Culture)}.");
        }

        if (row.SellPrice <= 0)
        {
            return (ProductUnitField.SellPrice, $"nhập giá bán của một {row.Name.Trim()}.");
        }

        return FormInput.Optional(row.Barcode) is { } barcode && !Barcode.IsValid(barcode)
            ? (ProductUnitField.Barcode, "mã vạch không hợp lệ.")
            : null;
    }

    private string? QuestionFor(ProductUnitRow row)
    {
        var name = row.Name.Trim();
        return IsLoss(row)
            ? $"Giá một {name} ({Vnd.Format(row.SellPrice)}) không cao hơn giá vốn {row.Factor} {Product.BaseUnit} ({Vnd.Format(Product.CostPrice * row.Factor)})."
            : IsDearer(row)
                ? $"Giá một {name} ({Vnd.Format(row.SellPrice)}) đắt hơn mua lẻ {row.Factor} {Product.BaseUnit} ({Vnd.Format(Product.SellPrice * row.Factor)})."
                : null;
    }

    private bool IsUnchanged(ProductUnitRow row) =>
        Product.Units.Any(u => ProductUnit.SameName(u.Name, row.Name) && u.Factor == row.Factor && u.SellPrice == row.SellPrice);

    private bool IsLoss(ProductUnitRow row) => Product.CostPrice > 0 && row.SellPrice <= Product.CostPrice * row.Factor;

    private bool IsDearer(ProductUnitRow row) => Product.SellPrice > 0 && row.SellPrice > Product.SellPrice * row.Factor;
}
