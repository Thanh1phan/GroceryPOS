using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Inventory;
using GroceryPOS.Application.Sales;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Inventory;
using GroceryPOS.Domain.Purchasing;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Application.Purchasing;

/// <summary>Outcome of a scan on the goods receipt editor.</summary>
public enum GoodsReceiptScanOutcome
{
    /// <summary>Nothing typed.</summary>
    Empty = 0,

    /// <summary>A new line was added at the last cost price.</summary>
    Added = 1,

    /// <summary>The product was already on the receipt; its quantity was increased.</summary>
    Increased = 2,

    /// <summary>No product has this barcode or code.</summary>
    NotFound = 3,

    /// <summary>The product exists but is no longer sold (the domain refuses to receive it).</summary>
    Inactive = 4,

    /// <summary>The product is already on the receipt in another unit (e.g. scanned a can, the line is by the thùng).</summary>
    UnitMismatch = 5,
}

/// <summary>Where the price of a goods receipt line came from.</summary>
public enum GoodsReceiptPriceSource
{
    /// <summary>The current cost price (× the pack factor): the supplier has no recent price for this unit.</summary>
    CurrentCost = 0,

    /// <summary>What the chosen supplier charged for this product in this unit last time.</summary>
    LastPurchase = 1,

    /// <summary>Worked out from the price of another unit when the line switched unit (Ctrl+U).</summary>
    Converted = 2,

    /// <summary>Typed by the user, or a saved draft: never replaced automatically.</summary>
    Typed = 3,
}

public sealed record GoodsReceiptScanResult(GoodsReceiptScanOutcome Outcome, GoodsReceiptDraftLine? Line, string Message);

/// <summary>
/// One product on the goods receipt editor, with the same amount pipeline as <see cref="GoodsReceiptLine"/>
/// (cost × quantity − line discount − share of the receipt discount) and a preview of what completing it will do to
/// the product: new moving-average cost (as <c>Product.ApplyPurchaseCost</c>), shelf price after and margin.
/// Quantity and cost are in <see cref="Unit"/> – the base unit or a pack such as "thùng" (<see cref="UnitFactor"/>
/// base units); the preview, stock and margin are always worked out per base unit.
/// </summary>
public sealed class GoodsReceiptDraftLine
{
    internal GoodsReceiptDraftLine(StockItem product, decimal quantity, decimal unitCost, StockPack? pack = null)
    {
        Product = product;
        Quantity = quantity;
        UnitCost = unitCost;
        PackName = pack?.Name;
        UnitFactor = pack?.Factor ?? 1;
    }

    /// <summary>Where <see cref="UnitCost"/> came from; only a price the user did not type follows a supplier change.</summary>
    public GoodsReceiptPriceSource PriceSource { get; internal set; }

    /// <summary>What the receipt's supplier charged for this product in the line's unit last time; null when unknown.</summary>
    public SupplierPrice? LastPurchase { get; internal set; }

    /// <summary>
    /// How far <see cref="UnitCost"/> is from the supplier's last price for this unit, in percent (+ dearer); null when
    /// there is no last price.
    /// </summary>
    /// <summary>The supplier's last price for this unit (grid column); null when unknown.</summary>
    public decimal? LastPurchaseCost => LastPurchase?.UnitCost;

    public decimal? LastPurchaseChangePercent => LastPurchase is { UnitCost: > 0 } last
        ? Math.Round((UnitCost - last.UnitCost) * 100 / last.UnitCost, 1, MidpointRounding.AwayFromZero)
        : null;

    /// <summary>The product as last read (replaced by <see cref="GoodsReceiptDraft.RefreshCatalog"/>).</summary>
    public StockItem Product { get; internal set; }

    public int ProductId => Product.ProductId;

    public string ProductCode => Product.ProductCode;

    public string ProductName => Product.ProductName;

    /// <summary>Unit received: the pack name, or the product's base unit.</summary>
    public string Unit => PackName ?? Product.Unit;

    /// <summary>The product's base unit (stock unit).</summary>
    public string BaseUnit => Product.Unit;

    /// <summary>Pack the line is received in ("thùng"); null for the base unit.</summary>
    public string? PackName { get; internal set; }

    /// <summary>Base units in one <see cref="Unit"/> as the line was entered (1 for the base unit).</summary>
    public int UnitFactor { get; internal set; } = 1;

    public bool IsPack => PackName is not null;

    /// <summary>"thùng (24 lon)" for a pack, the base unit otherwise.</summary>
    public string UnitDisplay => IsPack ? $"{PackName} ({UnitFactor} {BaseUnit})" : BaseUnit;

    /// <summary>
    /// The pack was resized or removed in the catalog since the line was entered, so its quantity may no longer
    /// mean what the supplier delivered – the receipt is blocked until the user picks the unit again.
    /// </summary>
    public bool IsUnitStale => IsPack && Product.FindPack(PackName)?.Factor != UnitFactor;

    /// <summary>Stock when the editor was opened (tồn hiện tại).</summary>
    public decimal StockBefore => Product.StockQuantity;

    /// <summary>Cost price before this receipt (giá vốn hiện tại).</summary>
    public decimal CurrentCost => Product.CostPrice;

    public decimal CurrentSellPrice => Product.SellPrice;

    /// <summary>Current cost of one <see cref="Unit"/> (giá vốn × quy đổi) – the default price of a new line.</summary>
    public decimal CurrentUnitCost => Money.Round(CurrentCost * UnitFactor);

    /// <summary>Quantity in <see cref="Unit"/>.</summary>
    public decimal Quantity { get; internal set; }

    /// <summary>Quantity in the base unit: what enters the stock.</summary>
    public decimal BaseQuantity => ProductUnit.ToBaseQuantity(Quantity, UnitFactor);

    /// <summary>Supplier price of one <see cref="Unit"/> before discounts.</summary>
    public decimal UnitCost { get; internal set; }

    public decimal DiscountAmount { get; internal set; }

    /// <summary>Optional new shelf price of the base unit applied on completion.</summary>
    public decimal? NewSellPrice { get; internal set; }

    public decimal AllocatedDiscount { get; internal set; }

    /// <summary>Số lô (upper-cased); null when not written.</summary>
    public string? LotNumber { get; internal set; }

    /// <summary>Hạn sử dụng; null when the goods have none or it was not written.</summary>
    public DateOnly? ExpiryDate { get; internal set; }

    /// <summary>"A123 · 15/01/2027" for the grid; empty without a lot.</summary>
    public string LotDisplay => string.Join(" · ", new[] { LotNumber, ExpiryDate?.ToString("dd/MM/yyyy", Vnd.Culture) }.Where(s => s is not null));

    public decimal GrossAmount => Money.Round(UnitCost * Quantity);

    public decimal NetAmount => GrossAmount - DiscountAmount;

    public decimal FinalAmount => NetAmount - AllocatedDiscount;

    /// <summary>Landed cost of one <see cref="Unit"/> after all discounts (giá nhập thực tế).</summary>
    public decimal EffectiveUnitCost => Quantity > 0 ? Money.Round(FinalAmount / Quantity) : 0;

    /// <summary>Landed cost of one base unit – as <c>GoodsReceiptLine.EffectiveBaseUnitCost</c>.</summary>
    public decimal EffectiveBaseUnitCost => UnitFactor == 1 ? EffectiveUnitCost
        : BaseQuantity > 0 ? Money.Round(FinalAmount / BaseQuantity) : 0;

    public decimal StockAfter => StockBefore + BaseQuantity;

    /// <summary>Weighted-average cost after receiving this line – same formula as <c>Product.ApplyPurchaseCost</c>.</summary>
    public decimal NewAverageCost => StockBefore <= 0
        ? EffectiveBaseUnitCost
        : Math.Round(((StockBefore * CurrentCost) + (BaseQuantity * EffectiveBaseUnitCost)) / (StockBefore + BaseQuantity), 0, MidpointRounding.AwayFromZero);

    public decimal SellPriceAfter => NewSellPrice ?? CurrentSellPrice;

    /// <summary>Selling at or below the new cost – same rule as <see cref="GoodsReceiptPostedLine.IsBelowCost"/>.</summary>
    public bool IsBelowCost => SellPriceAfter <= NewAverageCost;

    /// <summary>Gross margin of the shelf price after receiving, in percent (null when the shelf price is 0).</summary>
    public decimal? MarginPercent => SellPriceAfter > 0
        ? Math.Round((SellPriceAfter - NewAverageCost) * 100 / SellPriceAfter, 1, MidpointRounding.AwayFromZero)
        : null;

    /// <summary>Landed cost vs. the current cost in percent (null when there is no current cost).</summary>
    public decimal? CostChangePercent => CurrentCost > 0
        ? Math.Round((EffectiveBaseUnitCost - CurrentCost) * 100 / CurrentCost, 1, MidpointRounding.AwayFromZero)
        : null;

    /// <summary>Short status for the grid.</summary>
    public string StatusName =>
        !Product.IsActive ? "Ngừng KD"
        : IsUnitStale ? "Đổi quy cách"
        : IsBelowCost ? "Bán ≤ giá vốn"
        : UnitCost == 0 ? "Giá nhập 0 ₫"
        : CostChangePercent is >= GoodsReceiptDraft.CostJumpPercent ? "Giá nhập tăng"
        : NewSellPrice is not null && NewSellPrice != CurrentSellPrice ? "Đổi giá bán"
        : string.Empty;
}

/// <summary>What <see cref="GoodsReceiptDraft.RefreshCatalog"/> found on the receipt's lines.</summary>
/// <param name="PriceChanged">Cost or shelf price changed (the preview the user reviewed is no longer right).</param>
/// <param name="StockChanged">Only the stock changed (sales or other receipts) – the new average cost moved a little.</param>
/// <param name="Discontinued">Products stopped (or deleted) since the receipt was opened; the draft is now blocked.</param>
/// <param name="UnitChanged">Lines whose pack (thùng, lốc…) was resized or removed meanwhile; the draft is now blocked.</param>
public sealed record GoodsReceiptCatalogRefresh(
    IReadOnlyList<GoodsReceiptDraftLine> PriceChanged,
    IReadOnlyList<GoodsReceiptDraftLine> StockChanged,
    IReadOnlyList<GoodsReceiptDraftLine> Discontinued,
    IReadOnlyList<GoodsReceiptDraftLine> UnitChanged)
{
    /// <summary>True when the user should look at the receipt again before posting it.</summary>
    public bool NeedsReview => PriceChanged.Count > 0 || Discontinued.Count > 0 || UnitChanged.Count > 0;
}

/// <summary>
/// UI-free state of the goods receipt editor (phiếu nhập hàng): supplier, lines scanned (<c>24*mã</c>) or picked
/// at the last cost price, line and receipt discounts allocated like the domain, amount paid (or "trả đủ"),
/// the resulting supplier debt, a per-line preview of the new average cost and margin, the blocker that keeps
/// "Lưu" / "Hoàn thành" disabled and <see cref="BuildRequest"/> for <see cref="IGoodsReceiptService.SaveDraftAsync"/>.
/// </summary>
public sealed class GoodsReceiptDraft
{
    /// <summary>A landed cost this many percent above the current cost is flagged.</summary>
    public const decimal CostJumpPercent = 20;

    private IReadOnlyList<StockItem> _catalog;
    private Dictionary<int, StockItem> _byId;
    private readonly List<GoodsReceiptDraftLine> _lines = [];
    private decimal _paidAmount;
    private IReadOnlyList<SupplierPrice> _supplierPrices = [];

    public GoodsReceiptDraft(IEnumerable<StockItem> catalog, bool canChangePrices)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog.ToList();
        _byId = _catalog.GroupBy(p => p.ProductId).ToDictionary(g => g.Key, g => g.First());
        CanChangePrices = canChangePrices;
    }

    /// <summary>Raised whenever anything on the receipt changes.</summary>
    public event EventHandler? Changed;

    public IReadOnlyList<StockItem> Catalog => _catalog;

    /// <summary>Whether the user may set new shelf prices (<c>prices.change</c>).</summary>
    public bool CanChangePrices { get; }

    /// <summary>Id of the saved draft; null until first saved.</summary>
    public int? Id { get; private set; }

    /// <summary>Receipt code (<c>PN261029-0001</c>) once saved.</summary>
    public string? Code { get; private set; }

    public int? SupplierId { get; private set; }

    public string? SupplierInvoiceNo { get; private set; }

    public string? Note { get; private set; }

    public decimal DiscountAmount { get; private set; }

    /// <summary>When set, the amount paid follows <see cref="Total"/> (thanh toán đủ).</summary>
    public bool PayInFull { get; private set; }

    /// <summary>True when something changed since the draft was loaded or last saved.</summary>
    public bool IsDirty { get; private set; }

    public IReadOnlyList<GoodsReceiptDraftLine> Lines => _lines;

    public decimal TotalQuantity => _lines.Sum(l => l.Quantity);

    public decimal GrossAmount => _lines.Sum(l => l.GrossAmount);

    public decimal LineDiscountTotal => _lines.Sum(l => l.DiscountAmount);

    /// <summary>After line discounts, before the receipt discount.</summary>
    public decimal Subtotal => _lines.Sum(l => l.NetAmount);

    public decimal Total => Math.Max(0, Subtotal - DiscountAmount);

    public decimal PaidAmount => PayInFull ? Total : _paidAmount;

    /// <summary>Unpaid part that becomes supplier debt on completion.</summary>
    public decimal DebtAmount => Math.Max(0, Total - PaidAmount);

    public IEnumerable<GoodsReceiptDraftLine> BelowCostLines => _lines.Where(l => l.IsBelowCost);

    /// <summary>Why the receipt cannot be saved or completed; null when it can.</summary>
    public string? Blocker =>
        SupplierId is null ? "Chưa chọn nhà cung cấp."
        : _lines.Count == 0 ? PurchasingErrors.EmptyReceipt.Message
        : _lines.FirstOrDefault(l => !l.Product.IsActive) is { } inactive ? $"Sản phẩm \"{inactive.ProductName}\" đã ngừng kinh doanh – hãy bỏ dòng này."
        : _lines.FirstOrDefault(l => l.IsUnitStale) is { } stale ? StaleUnitMessage(stale)
        : DiscountAmount > Subtotal ? PurchasingErrors.DiscountTooLarge.Message
        : PaidAmount > Total ? PurchasingErrors.OverPaid.Message
        : !CanChangePrices && _lines.Any(l => l.NewSellPrice is not null) ? PurchasingErrors.PriceChangeNotAllowed.Message
        : null;

    /// <summary>Non-blocking hints (below cost, zero cost, cost jumps), one per line.</summary>
    public IReadOnlyList<string> Warnings
    {
        get
        {
            var warnings = new List<string>();
            var below = _lines.Where(l => l.IsBelowCost).ToList();
            if (below.Count > 0)
            {
                warnings.Add($"{below.Count} SP có giá bán ≤ giá vốn mới: {string.Join(", ", below.Take(3).Select(l => l.ProductName))}{(below.Count > 3 ? "…" : string.Empty)}");
            }

            var free = _lines.Count(l => l.UnitCost == 0);
            if (free > 0)
            {
                warnings.Add($"{free} SP có giá nhập 0 ₫ (hàng tặng?).");
            }

            var jumps = _lines.Count(l => l.CostChangePercent >= CostJumpPercent);
            if (jumps > 0)
            {
                warnings.Add($"{jumps} SP có giá nhập tăng từ {CostJumpPercent:0}% trở lên so với giá vốn hiện tại.");
            }

            return warnings;
        }
    }

    public bool CanSave => Blocker is null;

    /// <summary>Rebuilds the editor from a saved draft (lines whose product is no longer in the catalog keep their snapshot).</summary>
    public static GoodsReceiptDraft FromDto(IEnumerable<StockItem> catalog, bool canChangePrices, GoodsReceiptDto receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        var draft = new GoodsReceiptDraft(catalog, canChangePrices)
        {
            Id = receipt.Id,
            Code = receipt.Code,
            SupplierId = receipt.SupplierId,
            SupplierInvoiceNo = receipt.SupplierInvoiceNo,
            Note = receipt.Note,
            DiscountAmount = receipt.DiscountAmount,
        };
        foreach (var l in receipt.Lines)
        {
            var product = draft._byId.GetValueOrDefault(l.ProductId)
                ?? new StockItem(l.ProductId, l.ProductCode, null, l.ProductName, 0, string.Empty, l.Unit, 0, 0, l.UnitCost, 0, IsActive: false);
            draft._lines.Add(new GoodsReceiptDraftLine(product, l.Quantity, l.UnitCost)
            {
                PriceSource = GoodsReceiptPriceSource.Typed,
                DiscountAmount = l.DiscountAmount,
                NewSellPrice = l.NewSellPrice,
                PackName = l.IsPack ? l.Unit : null,
                UnitFactor = l.IsPack ? l.UnitFactor : 1,
                LotNumber = l.LotNumber,
                ExpiryDate = l.ExpiryDate,
            });
        }

        draft.PayInFull = receipt.Total > 0 && receipt.PaidAmount == receipt.Total;
        draft._paidAmount = receipt.PaidAmount;
        draft.Allocate();
        return draft;
    }

    public GoodsReceiptDraftLine? Find(int productId) => _lines.FirstOrDefault(l => l.ProductId == productId);

    /// <summary>
    /// Changes the supplier. The previous supplier's prices are forgotten: lines whose price the user did not type go
    /// back to the current cost until <see cref="SetSupplierPrices"/> brings the new supplier's prices.
    /// </summary>
    public void SetSupplier(int? supplierId)
    {
        var id = supplierId is > 0 ? supplierId : null;
        if (id != SupplierId)
        {
            SupplierId = id;
            _supplierPrices = [];
            Reprice();
            OnChanged();
        }
    }

    /// <summary>The supplier's last prices the editor knows (empty until loaded).</summary>
    public IReadOnlyList<SupplierPrice> SupplierPrices => _supplierPrices;

    /// <summary>
    /// Takes the last prices of <paramref name="supplierId"/> (ignored when the user switched to another supplier
    /// meanwhile) and pre-fills them on every line whose price was not typed – by unit: the price of a thùng is the
    /// price last paid for a thùng of the same size, never a can price × 24. Returns how many line prices changed.
    /// </summary>
    public int SetSupplierPrices(int supplierId, IEnumerable<SupplierPrice> prices)
    {
        ArgumentNullException.ThrowIfNull(prices);
        if (supplierId != SupplierId)
        {
            return 0;
        }

        _supplierPrices = prices.ToList();
        var changed = Reprice();
        if (changed > 0)
        {
            OnChanged();
        }
        else
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return changed;
    }

    /// <summary>The supplier's last price for <paramref name="product"/> in <paramref name="pack"/> (null = base unit) at its current size.</summary>
    public SupplierPrice? LastPriceFor(StockItem product, StockPack? pack)
    {
        ArgumentNullException.ThrowIfNull(product);
        var factor = pack?.Factor ?? 1;
        return _supplierPrices.FirstOrDefault(p =>
            p.ProductId == product.ProductId
            && p.UnitFactor == factor
            && (factor == 1 || ProductUnit.SameName(p.Unit, pack!.Name)));
    }

    /// <summary>The price a new line starts at: the supplier's last price for that unit, otherwise the current cost × factor.</summary>
    private (decimal Cost, GoodsReceiptPriceSource Source, SupplierPrice? Last) DefaultPrice(StockItem product, StockPack? pack)
    {
        var last = LastPriceFor(product, pack);
        return last is not null
            ? (Money.Round(last.UnitCost), GoodsReceiptPriceSource.LastPurchase, last)
            : (Money.Round(Math.Max(0, product.CostPrice) * (pack?.Factor ?? 1)), GoodsReceiptPriceSource.CurrentCost, null);
    }

    /// <summary>Re-reads the last price of every line; lines priced automatically take the default price. Returns how many prices changed.</summary>
    private int Reprice()
    {
        var changed = 0;
        foreach (var line in _lines)
        {
            var pack = line.IsPack ? line.Product.FindPack(line.PackName) : null;
            var stale = line.IsUnitStale;
            line.LastPurchase = stale ? null : LastPriceFor(line.Product, pack);
            if (line.PriceSource == GoodsReceiptPriceSource.Typed || stale)
            {
                continue;
            }

            var (cost, source, _) = DefaultPrice(line.Product, pack);
            if (line.PriceSource == GoodsReceiptPriceSource.Converted && source == GoodsReceiptPriceSource.CurrentCost)
            {
                // Converted from a price of another unit: keep it unless this unit now has a price of its own.
                continue;
            }

            if (cost != line.UnitCost)
            {
                line.UnitCost = cost;
                if (line.DiscountAmount > line.GrossAmount)
                {
                    line.DiscountAmount = 0;
                }

                changed++;
            }

            line.PriceSource = source;
        }

        return changed;
    }

    public void SetReference(string? supplierInvoiceNo, string? note)
    {
        var invoice = Clean(supplierInvoiceNo);
        var cleanNote = Clean(note);
        if (invoice != SupplierInvoiceNo || cleanNote != Note)
        {
            SupplierInvoiceNo = invoice;
            Note = cleanNote;
            OnChanged();
        }
    }

    /// <summary>
    /// Adds a product at its last cost price (× the pack factor when <paramref name="unit"/> names a pack such as
    /// "thùng"), or increases the quantity of its line. Inactive products are refused as the domain would refuse
    /// them on save; a line already in another unit is not mixed – the user switches its unit instead.
    /// </summary>
    public Result<GoodsReceiptDraftLine> Add(int productId, decimal quantity = 1, string? unit = null)
    {
        if (!_byId.TryGetValue(productId, out var product))
        {
            return PurchasingErrors.ProductNotFound(productId);
        }

        if (!product.IsActive)
        {
            return Error.Validation($"Sản phẩm \"{product.ProductName}\" đã ngừng kinh doanh.");
        }

        if (ResolvePack(product, unit) is not { IsSuccess: true } resolved)
        {
            return Error.Validation($"Sản phẩm \"{product.ProductName}\" không có đơn vị \"{unit?.Trim()}\".");
        }

        var pack = resolved.Value;
        if (Find(productId) is { } existing)
        {
            if (!ProductUnit.SameName(existing.PackName, pack?.Name))
            {
                return Error.Conflict(UnitMismatchMessage(existing, pack?.Name ?? product.Unit));
            }

            var increased = RoundQty(existing.Quantity + quantity);
            if (increased > MaxQuantity)
            {
                return Error.Validation($"Số lượng nhập của \"{product.ProductName}\" quá lớn.");
            }

            existing.Quantity = increased;
            OnChanged();
            return existing;
        }

        var rounded = RoundQty(quantity);
        if (rounded <= 0 || rounded > MaxQuantity)
        {
            return Error.Validation($"Số lượng nhập của \"{product.ProductName}\" không hợp lệ.");
        }

        var (cost, source, last) = DefaultPrice(product, pack);
        var line = new GoodsReceiptDraftLine(product, rounded, cost, pack) { PriceSource = source, LastPurchase = last };
        _lines.Add(line);
        OnChanged();
        return line;
    }

    /// <summary>Barcode or product code scan (<c>24*8934588012112</c> = 24 units).</summary>
    public GoodsReceiptScanResult Scan(string? input)
    {
        var (quantity, text) = PosCart.ParseScan(input);
        if (text.Length == 0)
        {
            return new GoodsReceiptScanResult(GoodsReceiptScanOutcome.Empty, null, string.Empty);
        }

        StockPack? pack = null;
        var product = _catalog.FirstOrDefault(p => string.Equals(p.Barcode, text, StringComparison.Ordinal))
            ?? _catalog.FirstOrDefault(p => string.Equals(p.ProductCode, text, StringComparison.OrdinalIgnoreCase));
        if (product is null)
        {
            // The barcode printed on the case (mã thùng) receives a whole case.
            foreach (var candidate in _catalog)
            {
                if (candidate.PackUnits.FirstOrDefault(u => string.Equals(u.Barcode, text, StringComparison.Ordinal)) is { } match)
                {
                    product = candidate;
                    pack = match;
                    break;
                }
            }
        }

        if (product is null)
        {
            return new GoodsReceiptScanResult(GoodsReceiptScanOutcome.NotFound, null, $"Không tìm thấy sản phẩm có mã \"{text}\".");
        }

        if (!product.IsActive)
        {
            return new GoodsReceiptScanResult(GoodsReceiptScanOutcome.Inactive, null, $"Sản phẩm \"{product.ProductName}\" đã ngừng kinh doanh, không thể nhập.");
        }

        var existing = Find(product.ProductId);
        if (existing is not null && !ProductUnit.SameName(existing.PackName, pack?.Name))
        {
            return new GoodsReceiptScanResult(
                GoodsReceiptScanOutcome.UnitMismatch, existing, UnitMismatchMessage(existing, pack?.Name ?? product.Unit));
        }

        var added = Add(product.ProductId, quantity, pack?.Name);
        if (added.IsFailure)
        {
            return new GoodsReceiptScanResult(GoodsReceiptScanOutcome.NotFound, null, added.Error.Message);
        }

        var line = added.Value;
        var inBase = line.IsPack ? $" (= {FormatQty(line.BaseQuantity)} {line.BaseUnit})" : string.Empty;
        return new GoodsReceiptScanResult(
            existing is not null ? GoodsReceiptScanOutcome.Increased : GoodsReceiptScanOutcome.Added,
            line,
            $"{line.ProductName}: SL {FormatQty(line.Quantity)} {line.Unit}{inBase} × {Vnd.Format(line.UnitCost)}");
    }

    /// <summary>
    /// Adds reorder suggestions not on the receipt yet (quantity pre-filled; price as <see cref="Add"/>: the supplier's
    /// last price per unit, otherwise the cost); returns how many were added.
    /// </summary>
    public int AddSuggestions(IEnumerable<ReorderSuggestion> suggestions)
    {
        ArgumentNullException.ThrowIfNull(suggestions);
        var added = 0;
        foreach (var s in suggestions)
        {
            if (s.SuggestedQuantity <= 0 || Find(s.ProductId) is not null
                || !_byId.TryGetValue(s.ProductId, out var product) || !product.IsActive)
            {
                continue;
            }

            var last = LastPriceFor(product, null);
            var cost = last is not null ? Money.Round(last.UnitCost) : Money.Round(Math.Max(0, s.LastCostPrice));
            _lines.Add(new GoodsReceiptDraftLine(product, RoundQty(s.SuggestedQuantity), cost)
            {
                PriceSource = last is not null ? GoodsReceiptPriceSource.LastPurchase : GoodsReceiptPriceSource.CurrentCost,
                LastPurchase = last,
            });
            added++;
        }

        if (added > 0)
        {
            OnChanged();
        }

        return added;
    }

    /// <summary>Edits a line with the same rules (and messages) as <see cref="GoodsReceiptLine"/>; a rejected edit changes nothing.</summary>
    public Result UpdateLine(int productId, decimal quantity, decimal unitCost, decimal discountAmount = 0, decimal? newSellPrice = null)
    {
        if (Find(productId) is not { } line)
        {
            return Error.NotFound("Sản phẩm không có trong phiếu nhập.");
        }

        var name = line.ProductName;
        var qty = RoundQty(quantity);
        if (qty <= 0)
        {
            return Error.Validation($"Số lượng nhập của \"{name}\" phải lớn hơn 0.");
        }

        if (qty > MaxQuantity)
        {
            return Error.Validation($"Số lượng nhập của \"{name}\" quá lớn.");
        }

        if (unitCost < 0)
        {
            return Error.Validation($"Giá nhập của \"{name}\" không được âm.");
        }

        if (discountAmount < 0)
        {
            return Error.Validation($"Chiết khấu của \"{name}\" không được âm.");
        }

        if (newSellPrice is < 0)
        {
            return Error.Validation($"Giá bán mới của \"{name}\" không được âm.");
        }

        var cost = Money.Round(unitCost);
        var discount = Money.Round(discountAmount);
        if (discount > Money.Round(cost * qty))
        {
            return Error.Validation($"Chiết khấu của \"{name}\" vượt quá thành tiền.");
        }

        var price = newSellPrice is { } p ? Money.Round(p) : (decimal?)null;
        if (price is not null && price != line.NewSellPrice && !CanChangePrices)
        {
            return PurchasingErrors.PriceChangeNotAllowed;
        }

        if (cost != line.UnitCost)
        {
            line.PriceSource = GoodsReceiptPriceSource.Typed;
        }

        line.Quantity = qty;
        line.UnitCost = cost;
        line.DiscountAmount = discount;
        line.NewSellPrice = price;
        OnChanged();
        return Result.Success();
    }

    /// <summary>
    /// Sets the line's số lô and hạn sử dụng (both optional, blank clears) with the rules of the domain: lot number at most
    /// <see cref="StockLot.LotNumberLength"/> characters, no expiry date before <paramref name="today"/> (the store's date –
    /// expired goods are not received). A rejected value changes nothing.
    /// </summary>
    public Result SetLot(int productId, string? lotNumber, DateOnly? expiryDate, DateOnly today)
    {
        if (Find(productId) is not { } line)
        {
            return Error.NotFound("Sản phẩm không có trong phiếu nhập.");
        }

        if (CheckLot(line.ProductName, lotNumber, expiryDate, today) is { } error)
        {
            return error;
        }

        var number = StockLot.NormalizeLotNumber(lotNumber);
        if (number == line.LotNumber && expiryDate == line.ExpiryDate)
        {
            return Result.Success();
        }

        line.LotNumber = number;
        line.ExpiryDate = expiryDate;
        OnChanged();
        return Result.Success();
    }

    /// <summary>Why <see cref="SetLot"/> would refuse these values; null when they are fine.</summary>
    public static Error? CheckLot(string productName, string? lotNumber, DateOnly? expiryDate, DateOnly today)
    {
        try
        {
            StockLot.NormalizeLotNumber(lotNumber);
            StockLot.ValidateExpiry(expiryDate);
        }
        catch (DomainException ex)
        {
            return Error.Validation(ex.Message);
        }

        return expiryDate < today
            ? Error.Validation($"\"{productName}\" đã hết hạn sử dụng ({expiryDate:dd/MM/yyyy}) – không nhập hàng hết hạn.")
            : null;
    }

    /// <summary>
    /// Receives the line in another unit (<paramref name="unit"/>: a pack name, or null / the base unit name).
    /// The quantity is kept – as Ctrl+U at the till, 2 lon becomes 2 thùng – and the price follows the pack so the
    /// cost per base unit stays the same (240.000 ₫ / thùng from 10.000 ₫ / lon); a line discount larger than the new
    /// amount is dropped. Also re-applies a pack that was resized in the catalog (<see cref="GoodsReceiptDraftLine.IsUnitStale"/>).
    /// </summary>
    public Result<GoodsReceiptDraftLine> ChangeUnit(int productId, string? unit)
    {
        if (Find(productId) is not { } line)
        {
            return Error.NotFound("Sản phẩm không có trong phiếu nhập.");
        }

        if (ResolvePack(line.Product, unit) is not { IsSuccess: true } resolved)
        {
            return Error.Validation($"Sản phẩm \"{line.ProductName}\" không có đơn vị \"{unit?.Trim()}\".");
        }

        var pack = resolved.Value;
        var factor = pack?.Factor ?? 1;
        if (ProductUnit.SameName(pack?.Name, line.PackName) && factor == line.UnitFactor)
        {
            return line;
        }

        // A typed price keeps its price per base unit; otherwise the supplier's last price for the new unit wins.
        var converted = Money.Round(line.UnitCost * factor / line.UnitFactor);
        var last = LastPriceFor(line.Product, pack);
        decimal cost;
        GoodsReceiptPriceSource source;
        if (line.PriceSource == GoodsReceiptPriceSource.Typed)
        {
            (cost, source) = (converted, GoodsReceiptPriceSource.Typed);
        }
        else if (last is not null)
        {
            (cost, source) = (Money.Round(last.UnitCost), GoodsReceiptPriceSource.LastPurchase);
        }
        else if (line.PriceSource == GoodsReceiptPriceSource.CurrentCost)
        {
            (cost, source) = (Money.Round(Math.Max(0, line.Product.CostPrice) * factor), GoodsReceiptPriceSource.CurrentCost);
        }
        else
        {
            (cost, source) = (converted, GoodsReceiptPriceSource.Converted);
        }

        line.PackName = pack?.Name;
        line.UnitFactor = factor;
        line.UnitCost = cost;
        line.PriceSource = source;
        line.LastPurchase = last;
        if (line.DiscountAmount > line.GrossAmount)
        {
            line.DiscountAmount = 0;
        }

        OnChanged();
        return line;
    }

    /// <summary>The next larger unit of the line, wrapping round to the base unit (Ctrl+U); the line itself when the product has no packs.</summary>
    public Result<GoodsReceiptDraftLine> NextUnit(int productId)
    {
        if (Find(productId) is not { } line)
        {
            return Error.NotFound("Sản phẩm không có trong phiếu nhập.");
        }

        var packs = line.Product.PackUnits;
        if (packs.Count == 0)
        {
            return line.IsPack ? ChangeUnit(productId, null) : line;
        }

        if (line.IsUnitStale)
        {
            // Re-pick the same pack at its new size, or the base unit when it is gone.
            return ChangeUnit(productId, line.Product.FindPack(line.PackName)?.Name);
        }

        var next = packs.FirstOrDefault(p => p.Factor > line.UnitFactor);
        return ChangeUnit(productId, next?.Name);
    }

    public bool Remove(int productId)
    {
        var removed = _lines.RemoveAll(l => l.ProductId == productId) > 0;
        if (removed)
        {
            OnChanged();
        }

        return removed;
    }

    public Result SetDiscount(decimal amount)
    {
        if (amount < 0)
        {
            return Error.Validation("Chiết khấu phiếu nhập không được âm.");
        }

        DiscountAmount = Money.Round(amount);
        OnChanged();
        return Result.Success();
    }

    /// <summary>Sets the amount paid now and turns "trả đủ" off.</summary>
    public Result SetPaidAmount(decimal amount)
    {
        if (amount < 0)
        {
            return Error.Validation("Số tiền thanh toán không được âm.");
        }

        PayInFull = false;
        _paidAmount = Money.Round(amount);
        OnChanged();
        return Result.Success();
    }

    public void SetPayInFull(bool payInFull)
    {
        if (payInFull != PayInFull)
        {
            if (!payInFull)
            {
                _paidAmount = Total;
            }

            PayInFull = payInFull;
            OnChanged();
        }
    }

    /// <summary>
    /// Replaces the catalog snapshot taken when the editor opened with <paramref name="current"/> (sales, other
    /// receipts and price edits keep changing stock, cost and shelf price while a receipt is being typed in). Lines
    /// keep what the user entered; their preview (new average cost, margin, below-cost flag) follows the new figures.
    /// A product missing from <paramref name="current"/> is treated as no longer sold. Does not mark the draft dirty.
    /// </summary>
    public GoodsReceiptCatalogRefresh RefreshCatalog(IEnumerable<StockItem> current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var catalog = current.ToList();
        var byId = catalog.GroupBy(p => p.ProductId).ToDictionary(g => g.Key, g => g.First());
        var priced = new List<GoodsReceiptDraftLine>();
        var stocked = new List<GoodsReceiptDraftLine>();
        var stopped = new List<GoodsReceiptDraftLine>();
        var resized = new List<GoodsReceiptDraftLine>();
        foreach (var line in _lines)
        {
            var before = line.Product;
            var after = byId.GetValueOrDefault(line.ProductId) ?? before with { IsActive = false };
            var wasStale = line.IsUnitStale;
            if (before.IsActive && !after.IsActive)
            {
                stopped.Add(line);
            }
            else if (!wasStale && line.IsPack && after.FindPack(line.PackName)?.Factor != line.UnitFactor)
            {
                resized.Add(line);
            }
            else if (before.CostPrice != after.CostPrice || before.SellPrice != after.SellPrice)
            {
                priced.Add(line);
            }
            else if (before.StockQuantity != after.StockQuantity)
            {
                stocked.Add(line);
            }

            line.Product = after;
        }

        _catalog = catalog;
        _byId = byId;
        foreach (var line in _lines)
        {
            line.LastPurchase = line.IsUnitStale ? null : LastPriceFor(line.Product, line.IsPack ? line.Product.FindPack(line.PackName) : null);
        }

        Allocate();
        Changed?.Invoke(this, EventArgs.Empty);
        return new GoodsReceiptCatalogRefresh(priced, stocked, stopped, resized);
    }

    /// <summary>The request for <see cref="IGoodsReceiptService.SaveDraftAsync"/>; fails with the blocker.</summary>
    public Result<SaveGoodsReceiptRequest> BuildRequest()
    {
        if (Blocker is { } blocker)
        {
            return Error.Validation(blocker);
        }

        var lines = _lines
            .Select(l => new GoodsReceiptLineInput(
                l.ProductId, l.Quantity, l.UnitCost, l.DiscountAmount, l.NewSellPrice, l.PackName, l.IsPack ? l.UnitFactor : null, l.LotNumber, l.ExpiryDate))
            .ToList();
        return new SaveGoodsReceiptRequest(Id, SupplierId!.Value, lines, DiscountAmount, PaidAmount, SupplierInvoiceNo, Note);
    }

    /// <summary>Records that the draft was saved (keeps the lines, takes the id and code).</summary>
    public void MarkSaved(GoodsReceiptDto saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        Id = saved.Id;
        Code = saved.Code;
        IsDirty = false;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public static string FormatQty(decimal quantity) => quantity.ToString("#,0.###", Vnd.Culture);

    private const decimal MaxQuantity = 1_000_000;

    private static decimal RoundQty(decimal quantity) =>
        Math.Round(quantity, GoodsReceiptLine.QuantityDecimals, MidpointRounding.AwayFromZero);

    /// <summary>Message for a line whose pack no longer has the size it was entered with.</summary>
    public static string StaleUnitMessage(GoodsReceiptDraftLine line) =>
        line.Product.FindPack(line.PackName) is { } now
            ? $"Đơn vị \"{line.PackName}\" của \"{line.ProductName}\" đã đổi từ {line.UnitFactor} thành {now.Factor} {line.BaseUnit} – bấm Đổi đơn vị (Ctrl+U) và kiểm tra lại số lượng, giá nhập."
            : $"\"{line.ProductName}\" không còn đơn vị \"{line.PackName}\" – bấm Đổi đơn vị (Ctrl+U) để nhập theo {line.BaseUnit}.";

    private static string UnitMismatchMessage(GoodsReceiptDraftLine line, string scannedUnit) =>
        $"\"{line.ProductName}\" đang nhập theo {line.Unit} – không cộng {scannedUnit} vào dòng này. Nhập lại số lượng hoặc bấm Đổi đơn vị (Ctrl+U).";

    /// <summary>Success(null) for the base unit, Success(pack) for a known pack, Failure for an unknown unit name.</summary>
    private static Result<StockPack?> ResolvePack(StockItem product, string? unit)
    {
        if (string.IsNullOrWhiteSpace(unit) || ProductUnit.SameName(unit, product.Unit))
        {
            return Result.Success<StockPack?>(null);
        }

        return product.FindPack(unit) is { } pack
            ? Result.Success<StockPack?>(pack)
            : Error.Validation("unit");
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private void Allocate()
    {
        var shares = Money.Allocate(Math.Min(DiscountAmount, Subtotal), _lines.Select(l => l.NetAmount).ToList());
        for (var i = 0; i < _lines.Count; i++)
        {
            _lines[i].AllocatedDiscount = shares[i];
        }
    }

    private void OnChanged()
    {
        Allocate();
        IsDirty = true;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
