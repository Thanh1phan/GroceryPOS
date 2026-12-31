using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Inventory;
using GroceryPOS.Presentation.Mvp;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Presentation.Inventory;

/// <summary>The Hủy hàng hết hạn dialog as seen by its presenter.</summary>
public interface ILotWriteOffView : IView
{
    /// <summary>Commits a half-typed quantity and returns it (the numeric box only applies its text on leave/Enter).</summary>
    decimal CommitQuantity();

    void FocusQuantity();
}

/// <summary>
/// Hủy hàng hết hạn for one lot: the quantity found on the shelf (the whole lot by default, never more than it
/// holds), a note, the live value preview and the save call (<see cref="IInventoryService.WriteOffLotsAsync"/>).
/// </summary>
public sealed class LotWriteOffPresenter : Presenter<ILotWriteOffView>
{
    public const string Title = "Hủy hàng hết hạn";

    private ExpiringLotItem? _lot;

    public LotWriteOffPresenter(IServiceScopeFactory scopeFactory)
        : base(scopeFactory)
    {
    }

    public ExpiringLotItem Lot => _lot ?? throw new InvalidOperationException("Call For(lot) before using the presenter.");

    public decimal Quantity { get; private set; }

    public string? Note { get; private set; }

    /// <summary>The saved write-off, once <see cref="SaveAsync"/> succeeded.</summary>
    public LotWriteOffResult? WrittenOff { get; private set; }

    public string Heading => $"{Lot.ProductCode} – {Lot.ProductName}";

    public string LotText => $"{Lot.LotDisplay} · {Lot.DaysText.ToLowerInvariant()}"
        + (Lot.ReferenceCode is null ? string.Empty : $" · phiếu nhập {Lot.ReferenceCode}");

    public string LotStockText => $"Còn trong lô: {Qty(Lot.Quantity)} {Lot.Unit} · giá vốn {Vnd.Format(Lot.CostPrice)}/{Lot.Unit}";

    public string QuantityCaption => $"Số lượng hủy ({Lot.Unit})";

    public bool CanSave => Blocker is null;

    /// <summary>Why the write-off cannot be saved, or null.</summary>
    public string? Blocker => Quantity <= 0
        ? "Nhập số lượng hàng hết hạn cần hủy."
        : Quantity > Lot.Quantity
            ? $"Lô chỉ còn {Qty(Lot.Quantity)} {Lot.Unit} – không thể hủy {Qty(Quantity)}."
            : null;

    public decimal CostValue => Math.Round(Quantity * Lot.CostPrice, 0, MidpointRounding.AwayFromZero);

    /// <summary>The live preview under the fields.</summary>
    public (string Text, Tone Tone) Preview
    {
        get
        {
            if (Blocker is { } blocker)
            {
                return (blocker, Quantity <= 0 ? Tone.Muted : Tone.Danger);
            }

            var left = Lot.Quantity - Quantity;
            var rest = left > 0
                ? $"\nLô còn lại {Qty(left)} {Lot.Unit} – vẫn hiện trong danh sách hết hạn."
                : "\nLô sẽ hết tồn và biến khỏi danh sách.";
            return ($"Hủy {Qty(Quantity)} {Lot.Unit} (lý do \"Hết hạn sử dụng\") · giá vốn {Vnd.Format(CostValue)}{rest}", Tone.Danger);
        }
    }

    /// <summary>Chooses the lot to write off (the whole remaining quantity by default); call before the view is built.</summary>
    public LotWriteOffPresenter For(ExpiringLotItem lot)
    {
        _lot = lot ?? throw new ArgumentNullException(nameof(lot));
        Quantity = lot.Quantity;
        Note = null;
        WrittenOff = null;
        return this;
    }

    public void SetQuantity(decimal quantity) => Quantity = Math.Round(quantity, 3, MidpointRounding.AwayFromZero);

    public void SetNote(string? note) => Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();

    /// <summary>Saves the write-off; the message for the dialog's error banner, or null when saved.</summary>
    public async Task<string?> SaveAsync()
    {
        SetQuantity(View.CommitQuantity());
        if (Blocker is { } blocker)
        {
            View.FocusQuantity();
            return blocker;
        }

        var request = new LotWriteOffRequest([new LotWriteOffLine(Lot.LotId, Quantity)], Note);
        var result = await UseAsync<IInventoryService, Result<LotWriteOffResult>>(inventory => inventory.WriteOffLotsAsync(request));
        if (result.IsFailure)
        {
            return result.Error.Message;
        }

        WrittenOff = result.Value;
        return null;
    }

    private static string Qty(decimal value) => StockCountSheet.FormatQty(value);
}
