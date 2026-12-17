using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Sales;
using GroceryPOS.Presentation.Mvp;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Presentation.Sales;

/// <summary>The POS Tìm sản phẩm dialog as seen by its presenter.</summary>
public interface IProductSearchView : IView
{
    /// <summary>Replaces the result list and selects <paramref name="select"/> (or the first row when null).</summary>
    void ShowResults(IReadOnlyList<ProductSearchRow> rows, ProductSearchRow? select);

    /// <summary>Status line under the list (count, "gõ thêm để thu hẹp", errors, a changed price).</summary>
    void ShowStatus(string text, Tone tone);

    /// <summary>Wait cursor and the Chọn button while a search or the re-read before picking runs.</summary>
    void SetBusy(bool busy);

    /// <summary>Moves the keyboard into the result list (Enter on a changed term lands there first).</summary>
    void FocusResults();
}

/// <summary>What the cashier picked from the search: the product (re-read) and the quantity typed as "3*tên".</summary>
public sealed record ProductSearchPick(PosProductDto Product, decimal Quantity);

/// <summary>One result row; <see cref="StockTone"/> colours the stock cell (out of stock / not enough for the quantity).</summary>
public sealed record ProductSearchRow(
    PosProductDto Product,
    string Code,
    string Name,
    string Unit,
    decimal SellPrice,
    string StockText,
    Tone StockTone)
{
    public static ProductSearchRow From(PosProductDto product, decimal quantity)
    {
        var stock = CustomerDisplayState.FormatQuantity(product.StockQuantity) + (product.IsBaseUnit ? string.Empty : $" {product.BaseUnitName}");
        var (text, tone) = product.StockQuantity <= 0
            ? ($"Hết ({stock})", Tone.Danger)
            : product.ToBaseQuantity(quantity) > product.StockQuantity
                ? ($"{stock} · không đủ", Tone.Warning)
                : product.IsLowStock
                    ? ($"{stock} · sắp hết", Tone.Warning)
                    : (stock, Tone.Normal);
        return new ProductSearchRow(product, product.Code, product.Name, product.Unit, product.SellPrice, text, tone);
    }
}

/// <summary>
/// Tìm sản phẩm (F3, or a name with several matches): type part of a name, code or barcode; "2*mì" keeps the quantity.
/// The newest search wins (a slow search can no longer replace the results of the term typed after it); Enter on a
/// term that has not been searched yet searches first instead of picking the previous term's row; and the picked
/// product is re-read so a product stopped, or a price changed, while the list stood open is shown, not sold.
/// </summary>
public sealed class ProductSearchPresenter : Presenter<IProductSearchView>
{
    /// <summary>Results asked from the lookup; a full page means there may be more.</summary>
    public const int Take = 50;

    public const string HintText = "Nhập tên, mã hoặc mã vạch để tìm sản phẩm.";

    private int _sequence;
    private int _pending;
    private bool _picking;
    private string? _searchedInput;
    private IReadOnlyList<ProductSearchRow> _rows = Array.Empty<ProductSearchRow>();

    public ProductSearchPresenter(IServiceScopeFactory scopeFactory)
        : base(scopeFactory)
    {
    }

    /// <summary>What the dialog opens with (the POS passes "2*mì" when the scan had a quantity).</summary>
    public string InitialTerm { get; private set; } = string.Empty;

    /// <summary>Quantity of the last search ("3*…" prefix, else 1).</summary>
    public decimal Quantity { get; private set; } = 1;

    public IReadOnlyList<ProductSearchRow> Rows => _rows;

    /// <summary>Set when <see cref="PickAsync"/> succeeded; the dialog then closes with OK.</summary>
    public ProductSearchPick? Selected { get; private set; }

    public bool IsBusy => _pending > 0 || _picking;

    public ProductSearchPresenter For(string? term)
    {
        InitialTerm = term?.Trim() ?? string.Empty;
        return this;
    }

    /// <summary>Searches <paramref name="input"/> (debounced by the view); only the newest search updates the list.</summary>
    public async Task SearchAsync(string? input)
    {
        var raw = input?.Trim() ?? string.Empty;
        var (quantity, text) = PosCart.ParseScan(raw);
        var ticket = ++_sequence;
        _searchedInput = raw;

        if (text.Length == 0)
        {
            Quantity = quantity;
            _rows = Array.Empty<ProductSearchRow>();
            if (ViewAlive)
            {
                View.ShowResults(_rows, null);
                View.ShowStatus(HintText, Tone.Muted);
                View.SetBusy(IsBusy);
            }

            return;
        }

        _pending++;
        SetBusy();
        IReadOnlyList<PosProductDto>? found = null;
        string? failure = null;
        try
        {
            found = await UseAsync<IPosLookupService, IReadOnlyList<PosProductDto>>(s => s.SearchAsync(text, Take));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            failure = ex.Message;
        }
        finally
        {
            _pending--;
        }

        if (!ViewAlive)
        {
            return;
        }

        if (ticket != _sequence)
        {
            SetBusy();
            return;
        }

        Quantity = quantity;
        if (failure is not null)
        {
            // Do not leave the previous term's rows to be picked under the new term.
            _rows = Array.Empty<ProductSearchRow>();
            _searchedInput = null;
            View.ShowResults(_rows, null);
            View.ShowStatus($"Không tìm được sản phẩm ({failure}). Nhấn Enter để thử lại.", Tone.Danger);
        }
        else
        {
            _rows = found!.Select(p => ProductSearchRow.From(p, quantity)).ToList();
            View.ShowResults(_rows, null);
            View.ShowStatus(CountText(text), _rows.Count == 0 || _rows.Count >= Take ? Tone.Warning : Tone.Muted);
        }

        SetBusy();
    }

    /// <summary>
    /// Enter / double-click / Chọn. <paramref name="input"/> is the search box text: when it differs from the term the
    /// list shows (typed faster than the debounce), it is searched first – one match is picked, several wait in the
    /// list. Otherwise the selected row is re-read; true (with <see cref="Selected"/>) when it can go to the cart.
    /// </summary>
    public async Task<bool> PickAsync(string? input, ProductSearchRow? selected)
    {
        if (_picking)
        {
            return false;
        }

        var raw = input?.Trim() ?? string.Empty;
        if (_pending > 0 || !string.Equals(raw, _searchedInput, StringComparison.Ordinal))
        {
            await SearchAsync(raw);
            if (!ViewAlive || _rows.Count != 1)
            {
                if (ViewAlive && _rows.Count > 1)
                {
                    View.FocusResults();
                }

                return false;
            }

            selected = _rows[0];
        }

        if (selected is null || !_rows.Contains(selected))
        {
            if (_rows.Count == 1)
            {
                selected = _rows[0];
            }
            else
            {
                if (_rows.Count > 1)
                {
                    View.ShowStatus("Chọn một sản phẩm trong danh sách rồi nhấn Enter.", Tone.Warning);
                    View.FocusResults();
                }

                return false;
            }
        }

        _picking = true;
        var ticket = _sequence;
        SetBusy();
        Result<PosProductDto> fresh;
        try
        {
            fresh = await UseAsync<IPosLookupService, Result<PosProductDto>>(s => s.FindForScanAsync(selected.Code));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _picking = false;
            if (ViewAlive)
            {
                View.ShowStatus($"Không kiểm tra lại được sản phẩm ({ex.Message}). Thử lại.", Tone.Danger);
                SetBusy();
            }

            return false;
        }

        _picking = false;
        if (!ViewAlive)
        {
            return false;
        }

        SetBusy();
        if (ticket != _sequence)
        {
            // A newer search replaced the list while re-reading: do not sell what is no longer shown.
            return false;
        }

        var shown = selected.Product;
        var current = fresh.IsSuccess && fresh.Value.Id == shown.Id ? shown.SameUnitOf(fresh.Value) : null;
        if (current is null)
        {
            _rows = _rows.Where(r => r != selected).ToList();
            View.ShowResults(_rows, null);
            View.ShowStatus(
                $"\"{shown.Name}\" không còn bán được: {(fresh.IsFailure ? fresh.Error.Message : fresh.Value.Id != shown.Id ? "mã đã chuyển sang sản phẩm khác." : $"đơn vị \"{shown.Unit}\" vừa được thay đổi.")}",
                Tone.Danger);
            return false;
        }

        if (current != shown)
        {
            var row = ProductSearchRow.From(current, Quantity);
            _rows = _rows.Select(r => r == selected ? row : r).ToList();
            View.ShowResults(_rows, row);
            if (current.SellPrice != shown.SellPrice)
            {
                View.ShowStatus(
                    $"Giá \"{shown.Name}\" vừa đổi từ {Vnd.Format(shown.SellPrice)} thành {Vnd.Format(current.SellPrice)}. "
                    + "Báo lại giá cho khách rồi nhấn Enter lần nữa.",
                    Tone.Warning);
                return false;
            }
        }

        Selected = new ProductSearchPick(current, Quantity);
        return true;
    }

    private string CountText(string text)
    {
        var quantity = Quantity != 1 ? $" · số lượng {CustomerDisplayState.FormatQuantity(Quantity)}" : string.Empty;
        return _rows.Count switch
        {
            0 => $"Không tìm thấy sản phẩm đang bán phù hợp với \"{text}\".",
            >= Take => $"Hiển thị {Take} sản phẩm đầu tiên{quantity} – gõ thêm để thu hẹp.",
            _ => $"Tìm thấy {_rows.Count} sản phẩm{quantity}.",
        };
    }

    private void SetBusy()
    {
        if (ViewAlive)
        {
            View.SetBusy(IsBusy);
        }
    }
}
