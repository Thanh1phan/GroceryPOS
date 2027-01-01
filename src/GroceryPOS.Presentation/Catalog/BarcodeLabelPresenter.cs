using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Catalog.Labels;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Sales;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Sales;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Presentation.Catalog;

/// <summary>One product on the label list and how many labels to print for it.</summary>
public sealed record LabelLine(LabelProduct Product, int Copies)
{
    public string Name => Product.Name;

    public string PriceText => Product.ToLabel().PriceText;

    public string BarcodeText => Product.Barcode ?? "Chưa có mã vạch";

    public bool HasBarcode => Product.Barcode is not null;

    /// <summary>True when the code can be printed as bars (EAN-13 / EAN-8).</summary>
    public bool HasBars => EanSymbol.TryEncode(Product.Barcode) is not null;

    /// <summary>What the label will carry, for the grid.</summary>
    public string Note => !HasBarcode
        ? "Chưa có mã – tạo mã nội bộ hoặc in tem giá"
        : HasBars ? string.Empty : "Mã không phải EAN – in mã dạng chữ";

    public Tone NoteTone => HasBars ? Tone.Normal : HasBarcode ? Tone.Muted : Tone.Warning;
}

/// <summary>The In tem mã vạch dialog as seen by its presenter.</summary>
public interface IBarcodeLabelView : IView
{
    /// <summary>Replaces the list and selects row <paramref name="select"/> (null keeps the current row).</summary>
    void ShowLines(IReadOnlyList<LabelLine> lines, int? select);

    /// <summary>The line under the list: count of products, labels and pages, or what needs attention.</summary>
    void ShowSummary(string text, Tone tone);

    /// <summary>Opens Tìm sản phẩm for a term that matched no code exactly; null when cancelled.</summary>
    ProductSearchPick? SearchProduct(string term);

    /// <summary>Shows the print preview (print / choose printer from there).</summary>
    void ShowPrintPreview(LabelSheetPlan plan);
}

/// <summary>
/// In tem mã vạch: build a list of products (from Sản phẩm, a scan, a search or "hàng chưa có mã"), choose copies,
/// A4 sheet or 40×30 roll and where to start on a partly used sheet, then preview and print. Products without a
/// barcode get an in-store EAN-13 (20…) on request (<c>products.manage</c>); without it they print as price labels.
/// Every product is re-read before printing so a label never carries an old price or a code changed elsewhere.
/// </summary>
public sealed class BarcodeLabelPresenter : Presenter<IBarcodeLabelView>
{
    public const string Title = "In tem mã vạch";
    public const string EmptyList = "Chưa có sản phẩm nào – quét mã, nhập tên hoặc bấm \"Hàng chưa có mã\".";

    private readonly List<LabelLine> _lines = new();
    private IReadOnlyList<int> _initialIds = Array.Empty<int>();

    public BarcodeLabelPresenter(IServiceScopeFactory scopeFactory, ICurrentUser currentUser)
        : base(scopeFactory)
    {
        ArgumentNullException.ThrowIfNull(currentUser);
        CanAssign = currentUser.HasPermission(Permissions.ProductsManage);
    }

    /// <summary>Creating in-store codes writes to products, so it needs <c>products.manage</c>.</summary>
    public bool CanAssign { get; }

    public IReadOnlyList<LabelLine> Lines => _lines;

    public LabelLayout Layout { get; private set; } = LabelLayout.A4;

    /// <summary>First slot to print on (0-based; A4 only).</summary>
    public int StartSlot { get; private set; }

    public int TotalLabels => _lines.Sum(l => l.Copies);

    /// <summary>The products picked on Sản phẩm.</summary>
    public BarcodeLabelPresenter For(IReadOnlyList<int> productIds)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        _initialIds = productIds;
        return this;
    }

    /// <summary>Copies from a typed number: whole labels, 1 … 500.</summary>
    public static int ClampCopies(decimal value) =>
        (int)Math.Clamp(Math.Ceiling(value), 1, LabelSheetPlanner.MaxCopiesPerProduct);

    public async Task LoadAsync()
    {
        if (_initialIds.Count == 0)
        {
            Publish(null);
            return;
        }

        var result = await UseAsync<IBarcodeLabelService, Result<IReadOnlyList<LabelProduct>>>(s => s.GetProductsAsync(_initialIds));
        if (!ViewAlive)
        {
            return;
        }

        if (result.IsFailure)
        {
            View.ShowWarning(result.Error.Message, Title);
            Publish(null);
            return;
        }

        var stopped = 0;
        foreach (var product in result.Value)
        {
            if (product.IsActive)
            {
                Merge(product, 1);
            }
            else
            {
                stopped++;
            }
        }

        Publish(0);
        if (stopped > 0)
        {
            View.ShowInfo($"Bỏ qua {stopped} sản phẩm đã ngừng bán.", Title);
        }
    }

    /// <summary>A scan or typed text: "3*mã" adds three labels; an exact barcode/code adds at once, otherwise Tìm sản phẩm opens.</summary>
    public async Task AddAsync(string? input)
    {
        var (quantity, term) = PosCart.ParseScan(input);
        if (term.Length == 0)
        {
            return;
        }

        var copies = ClampCopies(quantity);
        var exact = await UseAsync<IBarcodeLabelService, Result<LabelProduct>>(s => s.FindAsync(term));
        if (!ViewAlive)
        {
            return;
        }

        LabelProduct product;
        if (exact.IsSuccess)
        {
            product = exact.Value;
        }
        else if (exact.Error.Code != "not_found")
        {
            View.ToastError(exact.Error.Message, Title);
            return;
        }
        else
        {
            if (View.SearchProduct(term) is not { } pick)
            {
                return;
            }

            copies = ClampCopies(pick.Quantity);
            var fresh = await UseAsync<IBarcodeLabelService, Result<IReadOnlyList<LabelProduct>>>(s => s.GetProductsAsync([pick.Product.Id]));
            if (!ViewAlive)
            {
                return;
            }

            if (fresh.IsFailure || fresh.Value.Count == 0)
            {
                View.ToastError(fresh.IsFailure ? fresh.Error.Message : SaleErrors.ProductNotFound(pick.Product.Id).Message, Title);
                return;
            }

            product = fresh.Value[0];
            if (!pick.Product.IsBaseUnit)
            {
                View.ShowInfo($"Tem in theo đơn vị lẻ ({product.Unit}) với giá {product.ToLabel().PriceText}.", Title);
            }
        }

        if (!product.IsActive)
        {
            View.ShowWarning($"Sản phẩm \"{product.Name}\" đã ngừng bán nên không in tem.", Title);
            return;
        }

        Publish(Merge(product, copies));
    }

    /// <summary>Adds every active product without a barcode (the usual first job: bulk and home-made goods).</summary>
    public async Task AddWithoutBarcodeAsync()
    {
        var result = await UseAsync<IBarcodeLabelService, Result<IReadOnlyList<LabelProduct>>>(s => s.ListWithoutBarcodeAsync());
        if (!ViewAlive)
        {
            return;
        }

        if (result.IsFailure)
        {
            View.ToastError(result.Error.Message, Title);
            return;
        }

        var added = 0;
        foreach (var product in result.Value.Where(p => _lines.All(l => l.Product.Id != p.Id)))
        {
            Merge(product, 1);
            added++;
        }

        Publish(null);
        if (added == 0)
        {
            View.ShowInfo(result.Value.Count == 0 ? "Mọi sản phẩm đang bán đều đã có mã vạch." : "Các sản phẩm chưa có mã đã có trong danh sách.", Title);
        }
        else
        {
            View.ToastSuccess($"Đã thêm {added} sản phẩm chưa có mã vạch.", Title);
        }
    }

    public void Remove(int index)
    {
        if (index < 0 || index >= _lines.Count)
        {
            return;
        }

        _lines.RemoveAt(index);
        Publish(_lines.Count == 0 ? null : Math.Min(index, _lines.Count - 1));
    }

    public void Clear()
    {
        _lines.Clear();
        Publish(null);
    }

    public void SetCopies(int index, decimal copies)
    {
        if (index < 0 || index >= _lines.Count)
        {
            return;
        }

        _lines[index] = _lines[index] with { Copies = ClampCopies(copies) };
        Publish(index);
    }

    /// <summary>One label per unit in stock (at least one): labelling a shelf after a delivery.</summary>
    public void CopiesFromStock()
    {
        for (var i = 0; i < _lines.Count; i++)
        {
            _lines[i] = _lines[i] with { Copies = ClampCopies(Math.Max(1, _lines[i].Product.StockQuantity)) };
        }

        Publish(null);
    }

    public void SetPaper(LabelPaper paper)
    {
        Layout = LabelLayout.For(paper);
        StartSlot = Math.Clamp(StartSlot, 0, Layout.PerPage - 1);
        if (Layout.PerPage == 1)
        {
            StartSlot = 0;
        }

        Publish(null);
    }

    /// <summary>Start on slot <paramref name="slot"/> (0-based) of the first sheet, to use up a partly used decal sheet.</summary>
    public void SetStartSlot(int slot)
    {
        StartSlot = Layout.PerPage == 1 ? 0 : Math.Clamp(slot, 0, Layout.PerPage - 1);
        Publish(null);
    }

    /// <summary>Gives the listed products that have no barcode an in-store code (asks first).</summary>
    public async Task AssignBarcodesAsync()
    {
        var missing = _lines.Where(l => !l.HasBarcode).ToList();
        if (missing.Count == 0)
        {
            View.ShowInfo("Các sản phẩm trong danh sách đều đã có mã vạch.", Title);
            return;
        }

        if (!CanAssign)
        {
            View.ShowWarning(BarcodeLabelService.AssignNotAllowed, Title);
            return;
        }

        if (!View.Confirm(AssignQuestion(missing.Count), Title, "Tạo mã"))
        {
            return;
        }

        await AssignAsync(missing);
    }

    /// <summary>Re-reads every product, offers in-store codes for those without one, then opens the preview.</summary>
    public async Task PreviewAsync()
    {
        if (_lines.Count == 0)
        {
            View.ShowWarning(EmptyList, Title);
            return;
        }

        if (!await RefreshAsync())
        {
            return;
        }

        var missing = _lines.Where(l => !l.HasBarcode).ToList();
        if (missing.Count > 0 && CanAssign
            && View.Confirm(AssignQuestion(missing.Count) + "\nBấm \"Hủy\" để vẫn xem trước, tem của các sản phẩm này chỉ có tên và giá.", Title, "Tạo mã rồi in"))
        {
            if (!await AssignAsync(missing))
            {
                return;
            }
        }

        if (_lines.Count == 0)
        {
            View.ShowWarning(EmptyList, Title);
            return;
        }

        if (TotalLabels > LabelSheetPlanner.MaxLabelsPerJob)
        {
            View.ShowWarning($"Mỗi lần in tối đa {Vnd.FormatNumber(LabelSheetPlanner.MaxLabelsPerJob)} tem – hãy bớt số tem hoặc chia làm nhiều lần.", Title);
            return;
        }

        View.ShowPrintPreview(Plan());
    }

    /// <summary>The print job for the current list.</summary>
    public LabelSheetPlan Plan() =>
        LabelSheetPlanner.Plan(Layout, _lines.Select(l => (l.Product.ToLabel(), l.Copies)), StartSlot);

    /// <summary>Summary line for the current list.</summary>
    public (string Text, Tone Tone) Summary()
    {
        if (_lines.Count == 0)
        {
            return (EmptyList, Tone.Muted);
        }

        var total = TotalLabels;
        if (total > LabelSheetPlanner.MaxLabelsPerJob)
        {
            return ($"{Vnd.FormatNumber(total)} tem – vượt quá {Vnd.FormatNumber(LabelSheetPlanner.MaxLabelsPerJob)} tem mỗi lần in.", Tone.Danger);
        }

        var pages = Plan().PageCount;
        var text = $"{_lines.Count} sản phẩm · {total} tem · {pages} {(Layout.Paper == LabelPaper.Roll40x30 ? "tem cuộn" : "tờ A4")}";
        var missing = _lines.Count(l => !l.HasBarcode);
        if (missing > 0)
        {
            return (text + $" · {missing} sản phẩm chưa có mã vạch" + (CanAssign ? " (sẽ hỏi tạo mã khi in)" : " (in tem giá)"), Tone.Warning);
        }

        return (text, Tone.Normal);
    }

    private static string AssignQuestion(int count) =>
        $"{count} sản phẩm chưa có mã vạch. Tạo mã vạch nội bộ (EAN-13 bắt đầu bằng 20) cho các sản phẩm này?\n" +
        "Mã được lưu vào sản phẩm và quét được ngay ở màn hình bán hàng.";

    private async Task<bool> AssignAsync(IReadOnlyList<LabelLine> missing)
    {
        var ids = missing.Select(l => l.Product.Id).ToList();
        var result = await UseAsync<IBarcodeLabelService, Result<IReadOnlyList<AssignedBarcode>>>(s => s.AssignInStoreBarcodesAsync(ids));
        if (!ViewAlive)
        {
            return false;
        }

        if (result.IsFailure)
        {
            View.ShowWarning(result.Error.Message, Title);
            return false;
        }

        if (!await RefreshAsync())
        {
            return false;
        }

        var kept = missing.Count - result.Value.Count;
        View.ToastSuccess(
            $"Đã tạo mã vạch cho {result.Value.Count} sản phẩm." + (kept > 0 ? $" {kept} sản phẩm đã có mã từ trước." : string.Empty),
            Title);
        return true;
    }

    /// <summary>Re-reads the listed products: new prices and codes are taken, removed or stopped products leave the list.</summary>
    private async Task<bool> RefreshAsync()
    {
        var ids = _lines.Select(l => l.Product.Id).ToList();
        var result = await UseAsync<IBarcodeLabelService, Result<IReadOnlyList<LabelProduct>>>(s => s.GetProductsAsync(ids));
        if (!ViewAlive)
        {
            return false;
        }

        if (result.IsFailure)
        {
            View.ShowWarning(result.Error.Message, Title);
            return false;
        }

        var fresh = result.Value.ToDictionary(p => p.Id);
        var dropped = new List<string>();
        var repriced = 0;
        for (var i = _lines.Count - 1; i >= 0; i--)
        {
            var line = _lines[i];
            if (!fresh.TryGetValue(line.Product.Id, out var product) || !product.IsActive)
            {
                dropped.Add(line.Product.Name);
                _lines.RemoveAt(i);
                continue;
            }

            if (product.SellPrice != line.Product.SellPrice)
            {
                repriced++;
            }

            _lines[i] = line with { Product = product };
        }

        Publish(null);
        if (dropped.Count > 0)
        {
            View.ShowWarning($"Bỏ khỏi danh sách vì đã ngừng bán hoặc không còn: {string.Join(", ", dropped)}.", Title);
        }

        if (repriced > 0)
        {
            View.ShowInfo($"Giá bán của {repriced} sản phẩm vừa thay đổi – tem in theo giá mới.", Title);
        }

        return true;
    }

    /// <summary>Adds copies to the product's line (or a new line); returns its index.</summary>
    private int Merge(LabelProduct product, int copies)
    {
        var index = _lines.FindIndex(l => l.Product.Id == product.Id);
        if (index >= 0)
        {
            _lines[index] = new LabelLine(product, ClampCopies(_lines[index].Copies + copies));
            return index;
        }

        _lines.Add(new LabelLine(product, ClampCopies(copies)));
        return _lines.Count - 1;
    }

    private void Publish(int? select)
    {
        if (!ViewAlive)
        {
            return;
        }

        View.ShowLines(_lines, select);
        var (text, tone) = Summary();
        View.ShowSummary(text, tone);
    }
}
