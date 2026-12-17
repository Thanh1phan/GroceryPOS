using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Sales;
using GroceryPOS.Presentation.Mvp;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Presentation.Sales;

/// <summary>The Kiểm tra giá dialog as seen by its presenter.</summary>
public interface IPriceCheckView : IView
{
    /// <summary>Redraws the product card and the add button from <see cref="PriceCheckPresenter.Card"/>.</summary>
    void Render();

    /// <summary>Selects the scan box text so the next scan replaces it.</summary>
    void SelectScan();
}

/// <summary>What the cashier chose to sell from the price check: the product and the quantity typed as "3*mã".</summary>
public sealed record PriceCheckPick(PosProductDto Product, decimal Quantity);

/// <summary>Everything the price-check card shows (computed, so the view only copies values).</summary>
public sealed record PriceCheckCard(
    string Name,
    Tone NameTone,
    string Codes,
    string Price,
    string Details,
    string? LineTotal,
    string? Stock,
    Tone StockTone,
    string? Note,
    Tone NoteTone,
    bool CanAdd,
    bool IsLooking);

/// <summary>
/// Kiểm tra giá (F12): scan or type a code to see price, unit, VAT and stock without touching the cart.
/// The newest scan wins (a slow lookup can no longer overwrite the product scanned after it), a "3*mã" prefix shows
/// the line total and is added with that quantity, and "Thêm vào giỏ" re-reads the product first so a price changed
/// or a product stopped while the dialog stood open is shown instead of being sold at the old figure.
/// </summary>
public sealed class PriceCheckPresenter : Presenter<IPriceCheckView>
{
    public const string EmptyText = "Chưa có sản phẩm.";

    private int _sequence;
    private int _pending;
    private bool _adding;
    private PosProductDto? _product;
    private decimal _quantity = 1;
    private string? _problem;
    private (string Text, Tone Tone)? _note;

    public PriceCheckPresenter(IServiceScopeFactory scopeFactory)
        : base(scopeFactory)
    {
    }

    /// <summary>False hides "Thêm vào giỏ" (look-up only).</summary>
    public bool AllowAdd { get; private set; } = true;

    /// <summary>Set when <see cref="AddAsync"/> succeeded; the dialog then closes with OK.</summary>
    public PriceCheckPick? Selected { get; private set; }

    public PosProductDto? Product => _product;

    public decimal Quantity => _quantity;

    public PriceCheckPresenter For(bool allowAdd)
    {
        AllowAdd = allowAdd;
        return this;
    }

    public PriceCheckCard Card => BuildCard();

    /// <summary>Looks up the scanned text; only the newest scan updates the card.</summary>
    public async Task CheckAsync(string? input)
    {
        var (quantity, code) = PosCart.ParseScan(input);
        if (code.Length == 0)
        {
            return;
        }

        var ticket = ++_sequence;
        _pending++;
        Render();
        Result<PosProductDto> result;
        try
        {
            result = await UseAsync<IPosLookupService, Result<PosProductDto>>(s => s.FindForScanAsync(code));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result = Result.Failure<PosProductDto>(Error.Validation($"Không tra được giá: {ex.Message}"));
        }
        finally
        {
            _pending--;
        }

        if (!ViewAlive)
        {
            return;
        }

        if (ticket == _sequence)
        {
            _note = null;
            if (result.IsSuccess)
            {
                _product = result.Value;
                _quantity = quantity;
                _problem = null;
            }
            else
            {
                _product = null;
                _quantity = 1;
                _problem = result.Error.Message;
            }

            View.SelectScan();
        }

        Render();
    }

    /// <summary>
    /// Ctrl+Enter / Thêm vào giỏ: re-reads the product; true (with <see cref="Selected"/> set) when it can go to the
    /// cart as shown, false when nothing is shown, a scan is still being looked up, or the price or availability changed.
    /// </summary>
    public async Task<bool> AddAsync()
    {
        if (!AllowAdd || _adding || _pending > 0 || _product is not { } shown)
        {
            return false;
        }

        _adding = true;
        var ticket = _sequence;
        Render();
        Result<PosProductDto> fresh;
        try
        {
            fresh = await UseAsync<IPosLookupService, Result<PosProductDto>>(s => s.FindForScanAsync(shown.Code));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _adding = false;
            _note = ($"Không kiểm tra lại được sản phẩm ({ex.Message}). Thử lại.", Tone.Danger);
            Render();
            return false;
        }

        _adding = false;
        if (!ViewAlive || ticket != _sequence)
        {
            // Closed, or a newer scan replaced the card while re-reading: do not sell what is no longer shown.
            Render();
            return false;
        }

        var current = fresh.IsSuccess && fresh.Value.Id == shown.Id ? shown.SameUnitOf(fresh.Value) : null;
        if (current is null)
        {
            _product = null;
            _problem = $"\"{shown.Name}\" không còn bán được: {(fresh.IsFailure ? fresh.Error.Message : fresh.Value.Id != shown.Id ? "mã đã chuyển sang sản phẩm khác." : $"đơn vị \"{shown.Unit}\" vừa được thay đổi.")}";
            _note = null;
            Render();
            return false;
        }

        _product = current;
        if (current.SellPrice != shown.SellPrice)
        {
            _note = ($"Giá vừa đổi từ {Vnd.Format(shown.SellPrice)} thành {Vnd.Format(current.SellPrice)}. "
                     + "Báo lại giá cho khách rồi nhấn Thêm vào giỏ lần nữa.", Tone.Warning);
            Render();
            return false;
        }

        Selected = new PriceCheckPick(current, _quantity);
        return true;
    }

    private void Render()
    {
        if (ViewAlive)
        {
            View.Render();
        }
    }

    private PriceCheckCard BuildCard()
    {
        var looking = _pending > 0 || _adding;
        if (_product is not { } product)
        {
            return new PriceCheckCard(
                _problem ?? (looking ? "Đang tìm…" : EmptyText),
                _problem is null ? Tone.Muted : Tone.Danger,
                string.Empty, string.Empty, string.Empty, null, null, Tone.Muted, null, Tone.Muted, false, looking);
        }

        var codes = product.Barcode is { Length: > 0 } barcode ? $"Mã {product.Code} · Mã vạch {barcode}" : $"Mã {product.Code}";
        var details = $"/ {product.Unit} · VAT {product.VatRate:0.#}% (đã gồm trong giá)";
        if (product.Units is { Count: > 1 } units)
        {
            details += "\n" + string.Join(" · ", units
                .Where(u => u.Factor != product.UnitFactor)
                .Select(u => u.Factor == 1
                    ? $"1 {u.Name}: {Vnd.Format(u.SellPrice)}"
                    : $"1 {u.Name} ({CustomerDisplayState.FormatQuantity(u.Factor)} {product.BaseUnitName}): {Vnd.Format(u.SellPrice)}"));
        }

        var lineTotal = _quantity != 1
            ? $"{CustomerDisplayState.FormatQuantity(_quantity)} {product.Unit} × {Vnd.Format(product.SellPrice)} = {Vnd.Format(Math.Round(_quantity * product.SellPrice, 0, MidpointRounding.AwayFromZero))}"
            : null;

        var stock = CustomerDisplayState.FormatQuantity(product.StockQuantity);
        var (stockText, stockTone) = product.StockQuantity <= 0
            ? ($"Hết hàng (tồn {stock})", Tone.Danger)
            : product.ToBaseQuantity(_quantity) > product.StockQuantity
                ? ($"Không đủ · chỉ còn {stock} {product.BaseUnitName}", Tone.Warning)
                : product.IsLowStock
                    ? ($"Sắp hết · còn {stock} {product.BaseUnitName}", Tone.Warning)
                    : ($"Còn {stock} {product.BaseUnitName}", Tone.Success);

        return new PriceCheckCard(
            product.Name, Tone.Normal, codes, Vnd.Format(product.SellPrice), details, lineTotal, stockText, stockTone,
            _note?.Text, _note?.Tone ?? Tone.Muted, AllowAdd && !looking, looking);
    }
}
