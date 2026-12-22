using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Inventory;
using GroceryPOS.Application.Sales;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Inventory;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Application.Purchasing;

/// <summary>
/// One product on the supplier return screen with the quantity and price picked to send back. Stock, receipt
/// quantities, limits and cost are kept in the product's base unit ("lon"); the pick (<see cref="Quantity"/>,
/// <see cref="UnitPrice"/>) is in <see cref="Unit"/>, which may be a pack such as "thùng" (<see cref="UnitFactor"/>).
/// </summary>
public sealed class SupplierReturnSheetLine
{
    private readonly ReturnableReceiptLineDto? _receiptLine;

    internal SupplierReturnSheetLine(
        int productId,
        string productCode,
        string? barcode,
        string productName,
        string unit,
        decimal stockQuantity,
        decimal costPrice,
        decimal? receivedQuantity,
        decimal returnedBefore,
        decimal maxQuantity,
        decimal defaultUnitPrice,
        decimal? maxUnitPrice,
        IReadOnlyList<StockPack>? packs = null,
        ReturnableReceiptLineDto? receiptLine = null)
    {
        ProductId = productId;
        ProductCode = productCode;
        Barcode = barcode;
        ProductName = productName;
        BaseUnit = unit;
        StockQuantity = stockQuantity;
        CostPrice = costPrice;
        ReceivedQuantity = receivedQuantity;
        ReturnedBefore = returnedBefore;
        BaseMaxQuantity = Math.Max(0, maxQuantity);
        BaseDefaultUnitPrice = defaultUnitPrice;
        BaseMaxUnitPrice = maxUnitPrice;
        Packs = packs ?? StockPackList.Empty;
        _receiptLine = receiptLine;
        UnitPrice = defaultUnitPrice;
    }

    public int ProductId { get; }
    public string ProductCode { get; }
    public string? Barcode { get; }
    public string ProductName { get; }

    /// <summary>The product's base unit ("lon"): stock and limits are in it.</summary>
    public string BaseUnit { get; }

    /// <summary>Unit the goods go back in: the pack name, or the base unit.</summary>
    public string Unit => PackName ?? BaseUnit;

    /// <summary>Pack picked for the return ("thùng"); null for the base unit.</summary>
    public string? PackName { get; private set; }

    /// <summary>Base units in one <see cref="Unit"/> as the pack was read (1 for the base unit).</summary>
    public int UnitFactor { get; private set; } = 1;

    public bool IsPack => PackName is not null;

    /// <summary>"thùng (24 lon)" for a pack, the base unit otherwise.</summary>
    public string UnitDisplay => IsPack ? $"{PackName} ({UnitFactor} {BaseUnit})" : BaseUnit;

    /// <summary>Packs (thùng, lốc…) the product can be returned in, smallest first.</summary>
    public IReadOnlyList<StockPack> Packs { get; internal set; }

    /// <summary>The pack was resized or removed on Sản phẩm after it was picked: the line must be re-checked.</summary>
    public bool IsUnitStale => IsPack && Packs.FirstOrDefault(p => ProductUnit.SameName(p.Name, PackName))?.Factor != UnitFactor;

    /// <summary>Stock on hand now (base unit); goods cannot be returned beyond it.</summary>
    public decimal StockQuantity { get; internal set; }

    /// <summary>Current moving-average cost of one base unit: the value at which the goods leave stock.</summary>
    public decimal CostPrice { get; internal set; }

    /// <summary>Quantity on the goods receipt in the base unit (null for a return not tied to a receipt).</summary>
    public decimal? ReceivedQuantity { get; }

    /// <summary>Base units of the receipt line already returned by earlier returns.</summary>
    public decimal ReturnedBefore { get; internal set; }

    /// <summary>Most that can be returned now in the base unit: receipt remainder and stock on hand, whichever is smaller.</summary>
    public decimal BaseMaxQuantity { get; internal set; }

    /// <summary>Most that can be returned now in <see cref="Unit"/> (whole packs for a pack).</summary>
    public decimal MaxQuantity => UnitFactor == 1 ? BaseMaxQuantity : Math.Floor(BaseMaxQuantity / UnitFactor);

    /// <summary>Default price of one base unit: landed cost of the receipt line, or the current cost.</summary>
    public decimal BaseDefaultUnitPrice { get; internal set; }

    /// <summary>Upper bound for the price of one base unit (landed cost of the receipt line); null = no bound.</summary>
    public decimal? BaseMaxUnitPrice { get; }

    /// <summary>Price used when the user does not type one, per <see cref="Unit"/>.</summary>
    public decimal DefaultUnitPrice => _receiptLine is { } r ? r.LandedCostOf(UnitFactor) : Money.Round(BaseDefaultUnitPrice * UnitFactor);

    /// <summary>Upper bound for the return price per <see cref="Unit"/>; null = no bound.</summary>
    public decimal? MaxUnitPrice => _receiptLine is { } r ? r.LandedCostOf(UnitFactor) : null;

    /// <summary>Quantity picked, in <see cref="Unit"/>.</summary>
    public decimal Quantity { get; internal set; }

    /// <summary>Quantity picked in the base unit: what leaves the stock.</summary>
    public decimal BaseQuantity => ProductUnit.ToBaseQuantity(Quantity, UnitFactor);

    /// <summary>Price per <see cref="Unit"/>.</summary>
    public decimal UnitPrice { get; internal set; }

    public bool IsSelected => Quantity > 0;

    /// <summary>Value of the line, rounded as <c>SupplierReturnLine.Amount</c>.</summary>
    public decimal Amount => Money.Round(Quantity * UnitPrice);

    /// <summary>Stock value leaving the store, as <c>SupplierReturnLine.CostValue</c>.</summary>
    public decimal CostValue => Money.Round(BaseQuantity * CostPrice);

    public bool PriceChanged => UnitPrice != DefaultUnitPrice;

    /// <summary>Nothing more can be returned from this line (already returned or out of stock).</summary>
    public bool IsExhausted => BaseMaxQuantity <= 0;

    /// <summary>"2 thùng (= 48 lon)" for a pack, "5 lon" otherwise.</summary>
    public string QuantityText => IsPack
        ? $"{SupplierReturnSheet.FormatQty(Quantity)} {PackName} (= {SupplierReturnSheet.FormatQty(BaseQuantity)} {BaseUnit})"
        : $"{SupplierReturnSheet.FormatQty(Quantity)} {BaseUnit}";

    /// <summary>Short note for the grid: why the line is limited.</summary>
    public string LimitText =>
        IsUnitStale ? "Đổi quy cách"
        : ReceivedQuantity is { } received && received - ReturnedBefore <= 0 ? "Đã trả hết"
        : StockQuantity <= 0 ? "Hết tồn kho"
        : IsPack && MaxQuantity == 0 ? $"Chưa đủ 1 {PackName}"
        : ReceivedQuantity is { } r && StockQuantity < r - ReturnedBefore ? $"Tồn chỉ còn {SupplierReturnSheet.FormatQty(StockQuantity)}"
        : string.Empty;

    internal StockPack? FindPack(string? name) => Packs.FirstOrDefault(p => ProductUnit.SameName(p.Name, name));

    internal void SetUnit(StockPack? pack)
    {
        PackName = pack?.Name;
        UnitFactor = pack?.Factor ?? 1;
    }
}

public enum SupplierReturnScanOutcome
{
    Empty,
    NotFound,
    NotOnReceipt,
    AtMaximum,
    Added,
    Increased,
    UnitMismatch,
}

public sealed record SupplierReturnScanResult(SupplierReturnScanOutcome Outcome, SupplierReturnSheetLine? Line, string Message)
{
    public bool IsSuccess => Outcome is SupplierReturnScanOutcome.Added or SupplierReturnScanOutcome.Increased;
}

/// <summary>What <see cref="SupplierReturnSheet.Refresh(ReturnableReceiptDto, IEnumerable{StockItem})"/> changed.</summary>
/// <param name="Lowered">Picked lines cut to what can still be returned (sold, returned or adjusted meanwhile).</param>
/// <param name="Updated">Picked lines whose stock, earlier returns or cost changed but whose pick still fits.</param>
/// <param name="SettlementChanged">Value, refund or debt offset differ (a new supplier debt or cost) with no line lowered.</param>
public sealed record SupplierReturnRefresh(
    IReadOnlyList<SupplierReturnSheetLine> Lowered,
    IReadOnlyList<SupplierReturnSheetLine> Updated,
    decimal DebtBefore,
    decimal DebtAfter,
    bool SettlementChanged)
{
    public bool DebtChanged => DebtBefore != DebtAfter;

    /// <summary>The user should look again before posting (what would be posted is not what was on screen).</summary>
    public bool NeedsReview => Lowered.Count > 0 || SettlementChanged;
}

/// <summary>
/// UI-free state of the supplier return screen (phiếu trả hàng NCC <c>TN…</c>). Two modes: against a completed goods
/// receipt (every receipt line listed, capped by what is left to return, price capped by the landed cost) or a free
/// return to a chosen supplier (products scanned from stock at their current cost). Settlement is either automatic
/// (offset the supplier's debt first, take the rest back in money) or a typed refund amount. Blockers mirror
/// <c>SupplierReturn.Create</c>, so what the screen shows is what <see cref="ISupplierReturnService.CreateAsync"/> posts.
/// </summary>
public sealed class SupplierReturnSheet
{
    /// <summary>One-click reasons offered next to the reason box.</summary>
    public static readonly IReadOnlyList<string> QuickReasons =
    [
        "Hàng lỗi / hư hỏng",
        "Hàng cận / hết hạn",
        "Giao sai hàng",
        "Giao thừa số lượng",
        "Hàng bán chậm",
    ];

    private readonly List<SupplierReturnSheetLine> _lines = new();
    private IReadOnlyList<StockItem> _catalog;
    private decimal _manualRefund;

    private SupplierReturnSheet(IEnumerable<StockItem> catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog.ToList();
    }

    /// <summary>Return against a completed goods receipt: every line of the receipt, nothing picked yet.</summary>
    public static SupplierReturnSheet FromReceipt(ReturnableReceiptDto receipt, IEnumerable<StockItem> catalog)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        var sheet = new SupplierReturnSheet(catalog)
        {
            Receipt = receipt,
            SupplierId = receipt.SupplierId,
            SupplierName = receipt.SupplierName,
            SupplierDebt = receipt.SupplierDebtBalance,
        };
        foreach (var line in receipt.Lines)
        {
            var product = sheet._catalog.FirstOrDefault(p => p.ProductId == line.ProductId);
            var sheetLine = new SupplierReturnSheetLine(
                line.ProductId,
                line.ProductCode,
                product?.Barcode,
                line.ProductName,
                line.Unit,
                line.StockQuantity,
                product?.CostPrice ?? line.LandedUnitCost,
                line.ReceivedQuantity,
                line.ReturnedQuantity,
                line.MaxReturnable,
                line.LandedUnitCost,
                line.LandedUnitCost,
                product?.PackUnits,
                line);

            // Goods received by the thùng are offered back by the thùng, while that pack still has the same size and
            // at least one whole case can still go back (otherwise the cans left are offered).
            if (line.ReceivedUnit is { } received
                && sheetLine.FindPack(received) is { } pack
                && pack.Factor == line.ReceivedUnitFactor
                && line.MaxReturnable >= pack.Factor)
            {
                sheetLine.SetUnit(pack);
                sheetLine.UnitPrice = sheetLine.DefaultUnitPrice;
            }

            sheet._lines.Add(sheetLine);
        }

        return sheet;
    }

    /// <summary>Free return (not tied to a receipt): products are scanned or picked from stock.</summary>
    public static SupplierReturnSheet ForSupplier(int supplierId, string supplierName, decimal debtBalance, IEnumerable<StockItem> catalog)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(supplierId);
        return new SupplierReturnSheet(catalog)
        {
            SupplierId = supplierId,
            SupplierName = supplierName,
            SupplierDebt = debtBalance,
        };
    }

    /// <summary>Raised whenever a line, the settlement, reason or note changes.</summary>
    public event EventHandler? Changed;

    /// <summary>The receipt this return is made against, or null for a free return.</summary>
    public ReturnableReceiptDto? Receipt { get; private set; }

    public bool IsAgainstReceipt => Receipt is not null;

    public int SupplierId { get; private init; }

    public string SupplierName { get; private init; } = string.Empty;

    /// <summary>What the store owes the supplier before this return.</summary>
    public decimal SupplierDebt { get; private set; }

    public IReadOnlyList<StockItem> Catalog => _catalog;

    public IReadOnlyList<SupplierReturnSheetLine> Lines => _lines;

    public IEnumerable<SupplierReturnSheetLine> SelectedLines => _lines.Where(l => l.IsSelected);

    public int SelectedLineCount => _lines.Count(l => l.IsSelected);

    /// <summary>Quantity picked in base units (2 thùng of 24 count as 48).</summary>
    public decimal TotalQuantity => _lines.Sum(l => l.BaseQuantity);

    /// <summary>Value of the goods sent back (giá trị hàng trả).</summary>
    public decimal Total => _lines.Sum(l => l.Amount);

    /// <summary>Stock value at the current average cost.</summary>
    public decimal CostValue => _lines.Sum(l => l.CostValue);

    /// <summary>Total − cost value: negative when the supplier takes the goods back below our average cost.</summary>
    public decimal CostDifference => Total - CostValue;

    /// <summary>True: offset the supplier's debt first and take only the rest back in money.</summary>
    public bool AutoSettle { get; private set; } = true;

    /// <summary>Money the supplier pays back now.</summary>
    public decimal RefundAmount => AutoSettle ? Math.Max(0, Total - SupplierDebt) : _manualRefund;

    public PaymentMethod RefundMethod { get; private set; } = PaymentMethod.Cash;

    /// <summary>Part of the value deducted from the supplier's debt (cấn trừ công nợ).</summary>
    public decimal DebtOffset => Total - RefundAmount;

    public decimal DebtAfter => SupplierDebt - DebtOffset;

    public string? Reason { get; private set; }

    public string? Note { get; private set; }

    /// <summary>Why the return cannot be posted yet, or null when it can.</summary>
    public string? Blocker
    {
        get
        {
            if (Receipt is { CanReturn: false } receipt)
            {
                return $"Phiếu nhập {receipt.Code} không còn hàng nào có thể trả (đã trả hết hoặc hết tồn kho).";
            }

            if (SelectedLineCount == 0)
            {
                return IsAgainstReceipt ? "Chọn sản phẩm và số lượng trả lại nhà cung cấp." : "Quét mã hoặc tìm sản phẩm cần trả nhà cung cấp.";
            }

            foreach (var line in SelectedLines)
            {
                if (line.IsUnitStale)
                {
                    return StaleUnitMessage(line);
                }

                if (line.BaseQuantity > line.StockQuantity)
                {
                    return $"Không đủ tồn kho để trả \"{line.ProductName}\" (tồn {FormatQty(line.StockQuantity)} {line.BaseUnit}).";
                }

                if (line.BaseQuantity > line.BaseMaxQuantity)
                {
                    return $"\"{line.ProductName}\" chỉ còn có thể trả tối đa {FormatQty(line.BaseMaxQuantity)} {line.BaseUnit}.";
                }

                if (line.MaxUnitPrice is { } max && line.UnitPrice > max)
                {
                    return $"Giá trả của \"{line.ProductName}\" không được cao hơn giá nhập {Vnd.Format(max)}"
                        + (line.IsPack ? $" / {line.PackName}." : ".");
                }
            }

            if (RefundAmount < 0 || RefundAmount > Total)
            {
                return $"Tiền NCC hoàn lại không được vượt quá giá trị hàng trả ({Vnd.Format(Total)}).";
            }

            if (DebtOffset > SupplierDebt)
            {
                return $"Công nợ với \"{SupplierName}\" chỉ còn {Vnd.Format(SupplierDebt)}. "
                    + $"Phần còn lại ({Vnd.Format(DebtOffset - SupplierDebt)}) cần nhận lại bằng tiền.";
            }

            if (Reason is null)
            {
                return "Vui lòng nhập lý do trả hàng.";
            }

            return null;
        }
    }

    public bool CanSubmit => Blocker is null;

    /// <summary>Short summary for the confirmation prompt.</summary>
    public string Summary
    {
        get
        {
            var parts = new List<string>();
            if (DebtOffset > 0)
            {
                parts.Add($"cấn trừ công nợ {Vnd.Format(DebtOffset)}");
            }

            if (RefundAmount > 0)
            {
                parts.Add($"nhận lại {Vnd.Format(RefundAmount)} {(RefundMethod == PaymentMethod.Cash ? "tiền mặt" : "chuyển khoản")}");
            }

            var settlement = parts.Count == 0 ? string.Empty : $" – {string.Join(", ", parts)}";
            return $"Trả {SelectedLineCount} sản phẩm cho {SupplierName}, giá trị {Vnd.Format(Total)}{settlement}";
        }
    }

    public static string FormatQty(decimal quantity) => quantity.ToString("#,0.###", Vnd.Culture);

    public SupplierReturnSheetLine? Find(int productId) => _lines.FirstOrDefault(l => l.ProductId == productId);

    public SupplierReturnSheetLine LineOf(int productId) =>
        Find(productId) ?? throw new ArgumentOutOfRangeException(nameof(productId), productId, "Sản phẩm không có trong phiếu trả hàng.");

    /// <summary>
    /// Barcode or product code scan (<c>6*mã</c> = 6 units). Against a receipt the product must be on it; a free
    /// return adds the product from stock. The quantity is capped at what can be returned.
    /// </summary>
    public SupplierReturnScanResult Scan(string? input)
    {
        var (quantity, text) = PosCart.ParseScan(input);
        if (text.Length == 0)
        {
            return new SupplierReturnScanResult(SupplierReturnScanOutcome.Empty, null, string.Empty);
        }

        StockPack? pack = null;
        var product = _catalog.FirstOrDefault(p => string.Equals(p.Barcode, text, StringComparison.Ordinal));
        if (product is null)
        {
            // The barcode printed on the case (thùng / lốc) returns a whole case.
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

        product ??= _catalog.FirstOrDefault(p => string.Equals(p.ProductCode, text, StringComparison.OrdinalIgnoreCase));
        var line = product is null
            ? _lines.FirstOrDefault(l => string.Equals(l.Barcode, text, StringComparison.Ordinal)
                || string.Equals(l.ProductCode, text, StringComparison.OrdinalIgnoreCase))
            : Find(product.ProductId);

        if (product is null && line is null)
        {
            return new SupplierReturnScanResult(SupplierReturnScanOutcome.NotFound, null, $"Không tìm thấy sản phẩm có mã \"{text}\".");
        }

        if (line is null && IsAgainstReceipt)
        {
            return new SupplierReturnScanResult(
                SupplierReturnScanOutcome.NotOnReceipt, null, $"\"{product!.ProductName}\" không có trong phiếu nhập {Receipt!.Code}.");
        }

        // A scan says which unit it is: the product's own barcode or code means the base unit, a case barcode the case.
        return Add(line?.ProductId ?? product!.ProductId, quantity, pack?.Name ?? (product?.Unit ?? line!.BaseUnit));
    }

    /// <summary>
    /// Adds <paramref name="quantity"/> of a product (free return: from stock; receipt: a receipt line).
    /// <paramref name="unit"/> null keeps the line's unit; a unit name (base unit or pack) switches a line that has
    /// nothing picked yet, and is refused on a line already picked in another unit.
    /// </summary>
    public SupplierReturnScanResult Add(int productId, decimal quantity = 1, string? unit = null)
    {
        var line = Find(productId);
        var existed = line is { IsSelected: true };
        if (line is null)
        {
            if (IsAgainstReceipt || _catalog.FirstOrDefault(p => p.ProductId == productId) is not { } product)
            {
                return new SupplierReturnScanResult(SupplierReturnScanOutcome.NotOnReceipt, null, "Sản phẩm không thể trả theo phiếu này.");
            }

            line = new SupplierReturnSheetLine(
                product.ProductId,
                product.ProductCode,
                product.Barcode,
                product.ProductName,
                product.Unit,
                product.StockQuantity,
                product.CostPrice,
                receivedQuantity: null,
                returnedBefore: 0,
                maxQuantity: product.StockQuantity,
                defaultUnitPrice: Money.Round(product.CostPrice),
                maxUnitPrice: null,
                packs: product.PackUnits);
            if (line.IsExhausted)
            {
                return new SupplierReturnScanResult(
                    SupplierReturnScanOutcome.AtMaximum, null, $"\"{product.ProductName}\" đã hết tồn kho, không thể trả nhà cung cấp.");
            }

            _lines.Add(line);
        }

        if (unit is not null)
        {
            var pack = ProductUnit.SameName(unit, line.BaseUnit) ? null : line.FindPack(unit);
            if (pack is null && !ProductUnit.SameName(unit, line.BaseUnit))
            {
                return new SupplierReturnScanResult(
                    SupplierReturnScanOutcome.NotFound, line, $"\"{line.ProductName}\" không có đơn vị \"{unit.Trim()}\".");
            }

            if (!ProductUnit.SameName(pack?.Name, line.PackName) || (pack?.Factor ?? 1) != line.UnitFactor)
            {
                if (line.IsSelected)
                {
                    return new SupplierReturnScanResult(
                        SupplierReturnScanOutcome.UnitMismatch,
                        line,
                        $"\"{line.ProductName}\" đang trả theo {line.Unit} – không cộng {pack?.Name ?? line.BaseUnit} vào dòng này. "
                        + "Nhập lại số lượng hoặc bấm Đổi đơn vị (Ctrl+U).");
                }

                line.SetUnit(pack);
                line.UnitPrice = line.DefaultUnitPrice;
            }
        }

        if (line.Quantity >= line.MaxQuantity)
        {
            OnChanged();
            return new SupplierReturnScanResult(
                SupplierReturnScanOutcome.AtMaximum,
                line,
                line.IsExhausted
                    ? $"\"{line.ProductName}\" không còn hàng để trả ({line.LimitText.ToLowerInvariant()})."
                    : line.MaxQuantity == 0
                        ? $"\"{line.ProductName}\" chỉ còn {FormatQty(line.BaseMaxQuantity)} {line.BaseUnit} có thể trả – chưa đủ 1 {line.Unit}, hãy trả theo {line.BaseUnit} (Ctrl+U)."
                        : $"\"{line.ProductName}\" đã chọn tối đa {FormatQty(line.MaxQuantity)} {line.Unit}.");
        }

        SetQuantity(productId, line.Quantity + quantity);
        return new SupplierReturnScanResult(
            existed ? SupplierReturnScanOutcome.Increased : SupplierReturnScanOutcome.Added,
            line,
            $"{line.ProductName}: trả {line.QuantityText} × {Vnd.Format(line.UnitPrice)}");
    }

    /// <summary>
    /// Returns the line in another unit (<paramref name="unit"/>: a pack name, or null / the base unit). The goods
    /// picked stay the same where they fit: 48 lon become 2 thùng, 30 lon become 1 thùng (whole packs only, capped at
    /// what is left), 2 thùng become 48 lon. A typed price keeps its price per base unit; a default price follows the
    /// new unit. Also re-applies a pack resized on Sản phẩm (<see cref="SupplierReturnSheetLine.IsUnitStale"/>).
    /// </summary>
    public Result<SupplierReturnSheetLine> ChangeUnit(int productId, string? unit)
    {
        var line = LineOf(productId);
        StockPack? pack = null;
        if (!string.IsNullOrWhiteSpace(unit) && !ProductUnit.SameName(unit, line.BaseUnit))
        {
            pack = line.FindPack(unit);
            if (pack is null)
            {
                return Error.Validation($"\"{line.ProductName}\" không có đơn vị \"{unit.Trim()}\".");
            }
        }

        var factor = pack?.Factor ?? 1;
        if (ProductUnit.SameName(pack?.Name, line.PackName) && factor == line.UnitFactor)
        {
            return line;
        }

        var baseQuantity = line.BaseQuantity;
        var typedBasePrice = line.PriceChanged ? line.UnitPrice / line.UnitFactor : (decimal?)null;
        line.SetUnit(pack);
        var quantity = factor == 1 ? baseQuantity : Math.Floor(baseQuantity / factor);
        line.Quantity = Math.Clamp(quantity, 0, line.MaxQuantity);
        line.UnitPrice = line.DefaultUnitPrice;
        if (typedBasePrice is { } basePrice)
        {
            var price = Money.Round(basePrice * factor);
            line.UnitPrice = line.MaxUnitPrice is { } max ? Math.Min(price, max) : price;
        }

        OnChanged();
        return line;
    }

    /// <summary>
    /// Ctrl+U: base unit → next larger pack → … → back to the base unit. A stale pack is first re-applied with its new size.
    /// </summary>
    public Result<SupplierReturnSheetLine> NextUnit(int productId)
    {
        var line = LineOf(productId);
        if (line.Packs.Count == 0)
        {
            return line.IsPack ? ChangeUnit(productId, null) : Error.Validation($"\"{line.ProductName}\" chưa có đơn vị quy đổi (thùng, lốc…).");
        }

        if (line.IsUnitStale)
        {
            if (line.FindPack(line.PackName) is { } resized)
            {
                // Same name, new size: re-read it without carrying the old factor's quantity over blindly.
                var before = line.Quantity;
                line.SetUnit(resized);
                line.Quantity = Math.Clamp(before, 0, line.MaxQuantity);
                line.UnitPrice = line.MaxUnitPrice is { } max ? Math.Min(line.DefaultUnitPrice, max) : line.DefaultUnitPrice;
                OnChanged();
                return line;
            }

            return ChangeUnit(productId, null);
        }

        var next = line.Packs.FirstOrDefault(p => p.Factor > line.UnitFactor);
        return ChangeUnit(productId, next?.Name);
    }

    public static string StaleUnitMessage(SupplierReturnSheetLine line) =>
        line.FindPack(line.PackName) is { } now
            ? $"Đơn vị \"{line.PackName}\" của \"{line.ProductName}\" đã đổi từ {line.UnitFactor} thành {now.Factor} {line.BaseUnit} – bấm Đổi đơn vị (Ctrl+U) và kiểm tra lại số lượng, giá trả."
            : $"\"{line.ProductName}\" không còn đơn vị \"{line.PackName}\" – bấm Đổi đơn vị (Ctrl+U) để trả theo {line.BaseUnit}.";

    /// <summary>Sets the quantity, rounded like stock quantities and clamped to 0…maximum returnable.</summary>
    public void SetQuantity(int productId, decimal quantity)
    {
        var line = LineOf(productId);
        var rounded = Math.Round(quantity, StockMovement.QuantityDecimals, MidpointRounding.AwayFromZero);
        line.Quantity = Math.Clamp(rounded, 0, line.MaxQuantity);
        OnChanged();
    }

    /// <summary>+1 / −1 for the stepper buttons.</summary>
    public void Step(int productId, int delta) => SetQuantity(productId, LineOf(productId).Quantity + delta);

    /// <summary>Takes everything returnable of the line, or nothing when it is already fully picked.</summary>
    public void ToggleLine(int productId)
    {
        var line = LineOf(productId);
        SetQuantity(productId, line.Quantity >= line.MaxQuantity ? 0 : line.MaxQuantity);
    }

    /// <summary>Picks everything returnable on every line.</summary>
    public void ReturnAll()
    {
        foreach (var line in _lines)
        {
            line.Quantity = line.MaxQuantity;
        }

        OnChanged();
    }

    /// <summary>Removes a free-return line; on a receipt the line stays and its quantity goes back to 0.</summary>
    public bool Remove(int productId)
    {
        if (Find(productId) is not { } line)
        {
            return false;
        }

        if (IsAgainstReceipt)
        {
            line.Quantity = 0;
        }
        else
        {
            _lines.Remove(line);
        }

        OnChanged();
        return true;
    }

    /// <summary>Sets the return price per unit (whole đồng, not above the receipt's landed cost).</summary>
    public Result SetUnitPrice(int productId, decimal unitPrice)
    {
        var line = LineOf(productId);
        if (unitPrice < 0 || unitPrice != Money.Round(unitPrice))
        {
            return Error.Validation("Giá trả phải là số nguyên đồng, không âm.");
        }

        if (line.MaxUnitPrice is { } max && unitPrice > max)
        {
            return Error.Validation($"Giá trả không được cao hơn giá nhập {Vnd.Format(max)}.");
        }

        line.UnitPrice = unitPrice;
        OnChanged();
        return Result.Success();
    }

    /// <summary>Offset the debt first and take only the rest back in money (default).</summary>
    public void SetAutoSettle(bool auto)
    {
        if (!auto)
        {
            _manualRefund = RefundAmount;
        }

        AutoSettle = auto;
        OnChanged();
    }

    /// <summary>Types the amount the supplier pays back now; the rest is deducted from the debt.</summary>
    public void SetRefundAmount(decimal amount)
    {
        _manualRefund = Math.Max(0, Money.Round(amount));
        AutoSettle = false;
        OnChanged();
    }

    /// <summary>The supplier pays back the whole value; the debt is left as it is.</summary>
    public void RefundEverything() => SetRefundAmount(Total);

    public void SetRefundMethod(PaymentMethod method)
    {
        if (method is not (PaymentMethod.Cash or PaymentMethod.BankTransfer))
        {
            throw new ArgumentOutOfRangeException(nameof(method), method, "Chỉ nhận tiền NCC hoàn lại bằng tiền mặt hoặc chuyển khoản.");
        }

        RefundMethod = method;
        OnChanged();
    }

    public void SetReason(string? reason)
    {
        Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        OnChanged();
    }

    public void SetNote(string? note)
    {
        Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        OnChanged();
    }

    /// <summary>
    /// Re-applies the receipt as it is now (earlier returns, stock, supplier debt) and the current products, keeping
    /// the picks, prices and settlement. A pick above what is left is lowered to it.
    /// </summary>
    public SupplierReturnRefresh Refresh(ReturnableReceiptDto receipt, IEnumerable<StockItem> catalog)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (Receipt is null || Receipt.ReceiptId != receipt.ReceiptId)
        {
            throw new InvalidOperationException("The sheet is not a return against this goods receipt.");
        }

        return Apply(catalog, receipt.SupplierDebtBalance, receipt, (line, product) =>
        {
            var fresh = receipt.Lines.FirstOrDefault(l => l.ProductId == line.ProductId);
            return (
                fresh?.StockQuantity ?? 0,
                fresh?.ReturnedQuantity ?? line.ReturnedBefore,
                fresh?.MaxReturnable ?? 0,
                product?.CostPrice ?? line.CostPrice);
        });
    }

    /// <summary>
    /// Free return: re-applies the current stock and cost of each product and the supplier's debt now. A product
    /// gone from the list counts as out of stock; a price left at the default follows the new cost.
    /// </summary>
    public SupplierReturnRefresh Refresh(decimal supplierDebt, IEnumerable<StockItem> catalog)
    {
        if (IsAgainstReceipt)
        {
            throw new InvalidOperationException("A return against a goods receipt is refreshed from the receipt.");
        }

        return Apply(catalog, supplierDebt, null, (line, product) => (
            product?.StockQuantity ?? 0,
            0m,
            Math.Max(0, product?.StockQuantity ?? 0),
            product?.CostPrice ?? line.CostPrice));
    }

    private SupplierReturnRefresh Apply(
        IEnumerable<StockItem> catalog,
        decimal supplierDebt,
        ReturnableReceiptDto? receipt,
        Func<SupplierReturnSheetLine, StockItem?, (decimal Stock, decimal ReturnedBefore, decimal Max, decimal Cost)> fresh)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var before = (Total, RefundAmount, DebtOffset);
        var debtBefore = SupplierDebt;
        _catalog = catalog.ToList();
        var lowered = new List<SupplierReturnSheetLine>();
        var updated = new List<SupplierReturnSheetLine>();
        foreach (var line in _lines)
        {
            var product = _catalog.FirstOrDefault(p => p.ProductId == line.ProductId);
            var (stock, returnedBefore, max, cost) = fresh(line, product);
            max = Math.Max(0, max);
            var changed = stock != line.StockQuantity || returnedBefore != line.ReturnedBefore || max != line.BaseMaxQuantity || cost != line.CostPrice;
            var wasStale = line.IsUnitStale;
            if (product is not null)
            {
                line.Packs = product.PackUnits;
            }

            changed |= !wasStale && line.IsUnitStale;
            line.StockQuantity = stock;
            line.ReturnedBefore = returnedBefore;
            line.BaseMaxQuantity = max;
            if (receipt is null && cost != line.CostPrice)
            {
                // Free return: the default price is the current cost; a typed price is kept.
                var followsCost = !line.PriceChanged;
                line.BaseDefaultUnitPrice = Money.Round(cost);
                if (followsCost)
                {
                    line.UnitPrice = line.DefaultUnitPrice;
                }
            }

            line.CostPrice = cost;
            if (line.Quantity > line.MaxQuantity)
            {
                line.Quantity = line.MaxQuantity;
                lowered.Add(line);
            }
            else if (changed && line.IsSelected)
            {
                updated.Add(line);
            }
        }

        if (receipt is not null)
        {
            Receipt = receipt;
        }

        SupplierDebt = supplierDebt;
        var settlementChanged = lowered.Count == 0 && SelectedLineCount > 0 && before != (Total, RefundAmount, DebtOffset);
        OnChanged();
        return new SupplierReturnRefresh(lowered, updated, debtBefore, supplierDebt, settlementChanged);
    }

    /// <summary>The request for <see cref="ISupplierReturnService.CreateAsync"/>, or the blocker as a validation error.</summary>
    public Result<CreateSupplierReturnRequest> BuildRequest()
    {
        if (Blocker is { } blocker)
        {
            return Error.Validation(blocker);
        }

        var refund = RefundAmount;
        return new CreateSupplierReturnRequest(
            SupplierId,
            SelectedLines
                .Select(l => new SupplierReturnLineInput(
                    l.ProductId, l.Quantity, l.PriceChanged ? l.UnitPrice : null, l.PackName, l.IsPack ? l.UnitFactor : null))
                .ToList(),
            Reason!,
            Receipt?.ReceiptId,
            refund,
            refund > 0 ? RefundMethod : null,
            Note,
            ExpectedSupplierDebt: SupplierDebt);
    }

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
