using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Partners;
using GroceryPOS.Domain.Promotions;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Application.Sales;

/// <summary>Member attached to the cart at the counter (looked up by phone).</summary>
public sealed record PosCustomer(
    int Id,
    string Code,
    string Name,
    string? Phone,
    int LoyaltyPoints,
    decimal CreditLimit = 0,
    decimal DebtBalance = 0)
{
    /// <summary>The store sells to this customer on account (hạn mức ghi nợ &gt; 0).</summary>
    public bool AllowsCredit => CreditLimit > 0;

    /// <summary>Còn được nợ: how much more can be put on account, as of the last time the customer was read.</summary>
    public decimal AvailableCredit => Math.Max(0, CreditLimit - DebtBalance);

    public static PosCustomer From(Customer customer) =>
        new(customer.Id, customer.Code, customer.Name, customer.Phone, customer.LoyaltyPoints, customer.CreditLimit, customer.DebtBalance);
}

/// <summary>One cart row. Amounts follow exactly the same rules as <see cref="SaleLine"/>.</summary>
public sealed class PosCartLine
{
    internal PosCartLine(PosProductDto product, decimal quantity)
    {
        Product = product;
        Quantity = quantity;
    }

    /// <summary>The product in the unit this line sells (<see cref="PosCart.ChangeUnit"/> switches it).</summary>
    public PosProductDto Product { get; internal set; }

    public decimal Quantity { get; internal set; }

    /// <summary>Quantity in the product's base unit: what the sale takes from stock.</summary>
    public decimal BaseQuantity => Product.ToBaseQuantity(Quantity);

    public DiscountInput? Discount { get; internal set; }

    // Flat properties so the cart grid can bind columns by name.
    public string Code => Product.Code;
    public string Name => Product.Name;
    public string Unit => Product.Unit;
    public decimal UnitPrice => Product.SellPrice;

    /// <summary>Price × quantity in whole đồng.</summary>
    public decimal GrossAmount => Money.Round(UnitPrice * Quantity);

    public decimal DiscountAmount => Discount is { IsNone: false } d ? d.ToDomain().AmountOn(GrossAmount) : 0;

    /// <summary>Taken off by a promotion (worked out by <see cref="PromotionEngine"/> on every change of the cart).</summary>
    public decimal PromotionDiscount { get; internal set; }

    /// <summary>The promotion this line takes part in (also a line bought to earn a gift), null when none.</summary>
    public AppliedPromotion? Promotion { get; internal set; }

    public bool HasPromotion => Promotion is not null;

    /// <summary>Amount after the line discount and the promotion, before invoice discount and points.</summary>
    public decimal NetAmount => GrossAmount - DiscountAmount - PromotionDiscount;

    /// <summary>"10%" / "5.000 ₫" / "KM −2.000 ₫" / empty, for the grid.</summary>
    public string DiscountText =>
        Discount is { IsNone: false } d ? d.ToDomain().ToString()
        : PromotionDiscount > 0 ? $"KM −{Vnd.Format(PromotionDiscount)}"
        : Promotion is not null ? "KM"
        : string.Empty;

    /// <summary>"KM0003 · Mua 2 tặng 1", for the grid and the status line; empty when none.</summary>
    public string PromotionText => Promotion is { } p ? $"{p.Code} · {p.Name}" : string.Empty;

    /// <summary>True when the cart takes the product below zero (shown as a warning; selling is still allowed by default).</summary>
    public bool ExceedsStock { get; internal set; }
}

/// <summary>
/// UI-free state of the POS counter: cart lines, discounts, member, points redemption and tender.
/// The screen only renders this object and forwards keystrokes; <see cref="BuildRequest"/> turns it into the
/// <see cref="CheckoutRequest"/> the checkout use case validates again server-side. Totals mirror
/// <see cref="Sale"/> so what the cashier sees is what gets charged.
/// </summary>
public sealed class PosCart
{
    /// <summary>Denominations used to suggest "khách đưa" amounts (VND notes).</summary>
    private static readonly decimal[] Notes = { 10_000, 20_000, 50_000, 100_000, 200_000, 500_000 };

    private readonly List<PosCartLine> _lines = new();
    private readonly LoyaltyPolicy _loyalty;
    private IReadOnlyList<PromotionRule> _promotionRules = Array.Empty<PromotionRule>();
    private Func<DateTime>? _storeClock;
    private IReadOnlyList<AppliedPromotion> _applied = Array.Empty<AppliedPromotion>();

    public PosCart(LoyaltyPolicy? loyalty = null)
    {
        _loyalty = loyalty ?? LoyaltyPolicy.Default;
    }

    /// <summary>Raised after any change so the screen can re-render.</summary>
    public event EventHandler? Changed;

    public IReadOnlyList<PosCartLine> Lines => _lines;

    public bool IsEmpty => _lines.Count == 0;

    public PosCustomer? Customer { get; private set; }

    public DiscountInput? InvoiceDiscount { get; private set; }

    public int PointsToRedeem { get; private set; }

    public PaymentMethod PaymentMethod { get; private set; } = PaymentMethod.Cash;

    /// <summary>
    /// "Ghi nợ" is on: whatever the customer does not pay now goes on their account. The tender is then a part payment
    /// (khách trả trước) with any method, and an empty amount means nothing is paid now.
    /// </summary>
    public bool IsOnAccount { get; private set; }

    /// <summary>
    /// Amount handed over by the customer. Null means "exact amount" (khách đưa đủ) – or nothing at all while
    /// <see cref="IsOnAccount"/> is on.
    /// </summary>
    public decimal? CashTendered { get; private set; }

    /// <summary>Transfer/card reference (mã giao dịch), optional.</summary>
    public string? PaymentReference { get; private set; }

    public string? Note { get; private set; }

    public decimal TotalQuantity => _lines.Sum(l => l.Quantity);

    public decimal GrossAmount => _lines.Sum(l => l.GrossAmount);

    public decimal LineDiscountTotal => _lines.Sum(l => l.DiscountAmount);

    /// <summary>Everything promotions take off the cart.</summary>
    public decimal PromotionDiscountTotal => _lines.Sum(l => l.PromotionDiscount);

    /// <summary>Promotions the cart gets now, in the order of their first line.</summary>
    public IReadOnlyList<AppliedPromotion> AppliedPromotions => _applied;

    /// <summary>Promotions running today, as last given by <see cref="SetPromotions"/>.</summary>
    public IReadOnlyList<PromotionRule> PromotionRules => _promotionRules;

    public decimal Subtotal => _lines.Sum(l => l.NetAmount);

    public decimal InvoiceDiscountAmount =>
        InvoiceDiscount is { IsNone: false } d ? d.ToDomain().AmountOn(Subtotal) : 0;

    public decimal PointsDiscountAmount => Money.Round(_loyalty.ValueOf(PointsToRedeem));

    public decimal Total => Math.Max(0, Subtotal - InvoiceDiscountAmount - PointsDiscountAmount);

    /// <summary>Everything taken off the gross amount (line + invoice discounts + points).</summary>
    public decimal TotalDiscount => GrossAmount - Total;

    /// <summary>Points the member would earn on this sale.</summary>
    public int PointsToEarn => Customer is null ? 0 : _loyalty.PointsFor(Total);

    /// <summary>Most points the member can redeem now: their balance, capped so points never exceed the amount due.</summary>
    public int MaxRedeemablePoints
    {
        get
        {
            if (Customer is null || _loyalty.PointValueVnd <= 0)
            {
                return 0;
            }

            var cap = (int)Math.Floor((Subtotal - InvoiceDiscountAmount) / _loyalty.PointValueVnd);
            return Math.Max(0, Math.Min(Customer.LoyaltyPoints, cap));
        }
    }

    /// <summary>Amount the customer pays with the selected method (cash: what was handed over).</summary>
    public decimal AmountPaid => (PaymentMethod, IsOnAccount) switch
    {
        (PaymentMethod.Cash, false) => CashTendered ?? Total,
        (PaymentMethod.Cash, true) => CashTendered ?? 0,
        (_, true) => Math.Min(CashTendered ?? 0, Total),
        _ => Total,
    };

    /// <summary>Part of the total put on the customer's account (0 when "Ghi nợ" is off or everything is paid now).</summary>
    public decimal OnAccountAmount => IsOnAccount ? Math.Max(0, Total - AmountPaid) : 0;

    /// <summary>What the customer will owe after this sale.</summary>
    public decimal DebtAfterSale => (Customer?.DebtBalance ?? 0) + OnAccountAmount;

    /// <summary>The least the customer has to pay now so the rest fits their credit limit.</summary>
    public decimal MinimumPrepayment => IsOnAccount ? Math.Max(0, Total - (Customer?.AvailableCredit ?? 0)) : 0;

    public decimal AmountDue => Math.Max(0, Total - AmountPaid - OnAccountAmount);

    /// <summary>Tiền thừa trả khách – only cash produces change.</summary>
    public decimal Change => PaymentMethod == PaymentMethod.Cash ? Math.Max(0, AmountPaid - Total) : 0;

    public bool HasDiscounts =>
        InvoiceDiscount is { IsNone: false } || _lines.Any(l => l.Discount is { IsNone: false });

    /// <summary>Why the cart cannot be paid yet, or null when <see cref="BuildRequest"/> will succeed.</summary>
    public string? CheckoutBlocker
    {
        get
        {
            if (IsEmpty)
            {
                return "Giỏ hàng đang trống.";
            }

            if (Total <= 0)
            {
                return "Tổng tiền phải lớn hơn 0 ₫.";
            }

            if (AmountDue > 0)
            {
                return $"Khách còn thiếu {Vnd.Format(AmountDue)}.";
            }

            if (OnAccountAmount > 0 && AmountPaid < MinimumPrepayment)
            {
                return $"Vượt hạn mức ghi nợ – khách cần trả trước ít nhất {Vnd.Format(MinimumPrepayment)}.";
            }

            return null;
        }
    }

    public bool CanCheckout => CheckoutBlocker is null;

    // ---- Lines -------------------------------------------------------------------------------

    /// <summary>
    /// Adds a scanned/searched product. Scanning the same product in the same unit again increases the existing undiscounted
    /// line (like <see cref="Sale.AddItem"/>); a discounted line is never merged into. Returns the affected line.
    /// </summary>
    public PosCartLine Add(PosProductDto product, decimal quantity = 1)
    {
        ArgumentNullException.ThrowIfNull(product);
        var rounded = ValidateQuantity(quantity);

        var line = FindMergeable(product);
        if (line is null)
        {
            line = new PosCartLine(product, rounded);
            _lines.Add(line);
        }
        else
        {
            line.Quantity = ValidateQuantity(line.Quantity + rounded);
        }

        OnChanged();
        return line;
    }

    /// <summary>
    /// Sells the line in another unit of the same product (lon → lốc → thùng), keeping the quantity. A % discount
    /// stays; a discount in đồng was agreed for the old price and is dropped. Merges into an undiscounted line already
    /// in that unit. Returns the line that now holds the goods.
    /// </summary>
    public PosCartLine ChangeUnit(PosCartLine line, string unitName)
    {
        EnsureOwned(line);
        var product = line.Product.InUnit(unitName)
            ?? throw new DomainException("sale.unit", $"\"{line.Name}\" không bán theo đơn vị \"{unitName}\".");
        if (product.UnitFactor == line.Product.UnitFactor)
        {
            return line;
        }

        var discount = line.Discount is { Kind: DiscountKind.Percent } ? line.Discount : null;
        if (discount is null && FindMergeable(product) is { } existing)
        {
            existing.Quantity = ValidateQuantity(existing.Quantity + line.Quantity);
            _lines.Remove(line);
            line = existing;
        }
        else
        {
            line.Product = product;
            line.Discount = discount;
        }

        OnChanged();
        return line;
    }

    public void SetQuantity(PosCartLine line, decimal quantity)
    {
        EnsureOwned(line);
        line.Quantity = ValidateQuantity(quantity);
        OnChanged();
    }

    /// <summary>+1 / −1 from the keypad; going below one unit removes the line.</summary>
    public void Increment(PosCartLine line, decimal step = 1)
    {
        EnsureOwned(line);
        var next = line.Quantity + step;
        if (next <= 0)
        {
            Remove(line);
            return;
        }

        SetQuantity(line, next);
    }

    public void Remove(PosCartLine line)
    {
        EnsureOwned(line);
        _lines.Remove(line);
        OnChanged();
    }

    public void SetLineDiscount(PosCartLine line, DiscountInput? discount)
    {
        EnsureOwned(line);
        line.Discount = Normalize(discount);
        OnChanged();
    }

    // ---- Promotions --------------------------------------------------------------------------

    /// <summary>
    /// The promotions running today and the store clock (store-local time) they are checked against. The cart is priced
    /// again on every change, so a promotion follows lines as they are scanned, changed or removed.
    /// </summary>
    public void SetPromotions(IReadOnlyList<PromotionRule> rules, Func<DateTime> storeClock)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(storeClock);
        _promotionRules = rules;
        _storeClock = storeClock;
        OnChanged();
    }

    /// <summary>
    /// Prices the cart again at the current store time (a promotion's hours may have started or ended while nothing was
    /// scanned). Returns true – after raising <see cref="Changed"/> – when the total changed.
    /// </summary>
    public bool Reprice()
    {
        var before = (Total, PromotionDiscountTotal);
        ApplyPromotions();
        if (before == (Total, PromotionDiscountTotal))
        {
            return false;
        }

        OnChanged();
        return true;
    }

    // ---- Invoice level -----------------------------------------------------------------------

    public void SetInvoiceDiscount(DiscountInput? discount)
    {
        InvoiceDiscount = Normalize(discount);
        OnChanged();
    }

    public void AttachCustomer(PosCustomer customer)
    {
        ArgumentNullException.ThrowIfNull(customer);
        if (Customer?.Id != customer.Id)
        {
            PointsToRedeem = 0;
        }

        if (Customer?.Id != customer.Id || !customer.AllowsCredit)
        {
            IsOnAccount = false; // "Ghi nợ" was agreed for one particular customer
        }

        Customer = customer;
        OnChanged();
    }

    public void DetachCustomer()
    {
        Customer = null;
        IsOnAccount = false;
        PointsToRedeem = 0;
        OnChanged();
    }

    /// <summary>Uses <paramref name="points"/> of the member's balance as a discount (0 cancels).</summary>
    public void RedeemPoints(int points)
    {
        if (points < 0)
        {
            throw new DomainException("sale.points", "Số điểm đổi không hợp lệ.");
        }

        if (points > 0)
        {
            if (Customer is null)
            {
                throw new DomainException("sale.points", "Vui lòng chọn khách hàng trước khi đổi điểm.");
            }

            if (points > Customer.LoyaltyPoints)
            {
                throw new DomainException("sale.points", $"Khách hàng chỉ có {Customer.LoyaltyPoints} điểm.");
            }

            if (points > MaxRedeemablePoints)
            {
                throw new DomainException(
                    "sale.points", $"Giá trị điểm đổi vượt quá số tiền hóa đơn (tối đa {MaxRedeemablePoints} điểm).");
            }
        }

        PointsToRedeem = points;
        OnChanged();
    }

    public void SetPaymentMethod(PaymentMethod method)
    {
        if (!Enum.IsDefined(method))
        {
            throw new DomainException("payment.method", "Phương thức thanh toán không hợp lệ.");
        }

        PaymentMethod = method;
        OnChanged();
    }

    /// <summary>
    /// Turns "Ghi nợ" on or off. A smaller amount already typed as "khách đưa" stays as the part paid now; one that
    /// covers the whole bill is dropped, otherwise nothing would be left to put on account.
    /// </summary>
    public void SetOnAccount(bool onAccount)
    {
        if (onAccount)
        {
            if (Customer is null)
            {
                throw new DomainException("sale.on_account", "Vui lòng chọn khách hàng trước khi ghi nợ.");
            }

            if (!Customer.AllowsCredit)
            {
                throw new DomainException(
                    "customer.credit",
                    $"Khách hàng \"{Customer.Name}\" chưa được phép mua ghi nợ. Đặt hạn mức ghi nợ ở màn hình Khách hàng.");
            }

            if (CashTendered >= Total)
            {
                CashTendered = null;
            }
        }

        IsOnAccount = onAccount;
        OnChanged();
    }

    /// <summary>Cash handed over; null or 0 means "exact amount" (nothing paid now while "Ghi nợ" is on).</summary>
    public void SetCashTendered(decimal? amount)
    {
        if (amount is < 0)
        {
            throw new DomainException("payment.amount", "Số tiền khách đưa không được âm.");
        }

        CashTendered = amount is null or 0 ? null : Money.Round(amount.Value);
        OnChanged();
    }

    public void SetPaymentReference(string? reference)
    {
        PaymentReference = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim();
        OnChanged();
    }

    public void SetNote(string? note)
    {
        Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        OnChanged();
    }

    /// <summary>Starts a new sale (after checkout or "Hủy đơn").</summary>
    public void Clear()
    {
        _lines.Clear();
        Customer = null;
        InvoiceDiscount = null;
        PointsToRedeem = 0;
        PaymentMethod = PaymentMethod.Cash;
        IsOnAccount = false;
        CashTendered = null;
        PaymentReference = null;
        Note = null;
        OnChanged();
    }

    /// <summary>
    /// Replaces the whole cart with a parked order (one <see cref="Changed"/> event). Lines are kept as they were –
    /// a discounted line stays separate from an undiscounted one of the same product. Discounts are re-validated;
    /// payment starts over (cash, exact amount, no points).
    /// </summary>
    public void Load(
        IEnumerable<(PosProductDto Product, decimal Quantity, DiscountInput? Discount)> lines,
        PosCustomer? customer = null,
        DiscountInput? invoiceDiscount = null,
        string? note = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var loaded = lines
            .Select(l => new PosCartLine(l.Product ?? throw new ArgumentException("Missing product.", nameof(lines)), ValidateQuantity(l.Quantity))
            {
                Discount = Normalize(l.Discount),
            })
            .ToList();
        var discount = Normalize(invoiceDiscount);

        _lines.Clear();
        _lines.AddRange(loaded);
        Customer = customer;
        InvoiceDiscount = discount;
        PointsToRedeem = 0;
        PaymentMethod = PaymentMethod.Cash;
        IsOnAccount = false;
        CashTendered = null;
        PaymentReference = null;
        Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        OnChanged();
    }

    /// <summary>
    /// Quick "khách đưa" buttons: the exact total followed by the next amounts a customer can hand over with
    /// common notes (e.g. 87.000 → 87.000, 90.000, 100.000, 200.000, 500.000).
    /// </summary>
    public IReadOnlyList<decimal> SuggestCashAmounts(int max = 5) => SuggestCashAmounts(Total, max);

    /// <summary>
    /// Quick "khách trả trước" buttons while "Ghi nợ" is on: the least the credit limit asks for (rounded up to
    /// 1.000 ₫), then common notes between that and the total.
    /// </summary>
    public IReadOnlyList<decimal> SuggestPrepayments(int max = 5)
    {
        if (!IsOnAccount || max <= 0)
        {
            return Array.Empty<decimal>();
        }

        var least = Math.Ceiling(MinimumPrepayment / 1_000m) * 1_000m;
        return Notes
            .Append(least)
            .Where(a => a > 0 && a >= least && a < Total)
            .Distinct()
            .Order()
            .Take(max)
            .ToList();
    }

    public static IReadOnlyList<decimal> SuggestCashAmounts(decimal total, int max = 5)
    {
        if (total <= 0 || max <= 0)
        {
            return Array.Empty<decimal>();
        }

        var suggestions = new SortedSet<decimal> { total };
        foreach (var note in Notes)
        {
            suggestions.Add(Math.Ceiling(total / note) * note);
        }

        // Large baskets: next round million too.
        suggestions.Add(Math.Ceiling(total / 1_000_000m) * 1_000_000m);
        return suggestions.Take(max).ToList();
    }

    /// <summary>
    /// Splits the cashier's quantity shortcut off a scan: <c>3*8934673000011</c> → (3, barcode),
    /// <c>1,5*GAO01</c> or <c>1.5*GAO01</c> → (1.5, code). Without a valid prefix the quantity is 1.
    /// </summary>
    public static (decimal Quantity, string Text) ParseScan(string? input)
    {
        var text = input?.Trim() ?? string.Empty;
        var star = text.IndexOf('*');
        if (star > 0 && star < text.Length - 1)
        {
            var number = text[..star].Trim().Replace(',', '.');
            if (decimal.TryParse(number, System.Globalization.NumberStyles.AllowDecimalPoint,
                    System.Globalization.CultureInfo.InvariantCulture, out var quantity) && quantity > 0)
            {
                return (quantity, text[(star + 1)..].Trim());
            }
        }

        return (1, text);
    }

    /// <summary>The request for <see cref="ICheckoutService.CheckoutAsync"/>; fails with the blocker when not payable.</summary>
    public Result<CheckoutRequest> BuildRequest()
    {
        if (CheckoutBlocker is { } blocker)
        {
            return Error.Validation(blocker);
        }

        var lines = _lines
            .Select(l => new CheckoutLine(l.Product.Id, l.Quantity, l.Discount, l.Product.IsBaseUnit ? null : l.Unit))
            .ToList();

        // Everything on account: no payment line at all.
        PaymentInput[] payments = AmountPaid <= 0
            ? []
            : [new PaymentInput(PaymentMethod, AmountPaid, PaymentMethod == PaymentMethod.Cash ? null : PaymentReference)];

        return new CheckoutRequest(lines, payments, Customer?.Id, InvoiceDiscount, PointsToRedeem, Note, OnAccountAmount, Total);
    }

    /// <summary>Same pricing as <see cref="Sale.ApplyPromotions"/>: the till shows exactly what checkout charges.</summary>
    private void ApplyPromotions()
    {
        if (_promotionRules.Count == 0 || _storeClock is null || _lines.Count == 0)
        {
            foreach (var line in _lines)
            {
                line.PromotionDiscount = 0;
                line.Promotion = null;
            }

            _applied = Array.Empty<AppliedPromotion>();
            return;
        }

        var pricing = PromotionEngine.Apply(
            _lines.Select(l => new PricingLine(l.Product.Id, l.BaseQuantity, l.GrossAmount, l.Discount is { IsNone: false })).ToList(),
            _promotionRules,
            _storeClock());
        var byId = pricing.Applied.ToDictionary(a => a.PromotionId);
        for (var i = 0; i < _lines.Count; i++)
        {
            _lines[i].PromotionDiscount = pricing.LineDiscounts[i];
            _lines[i].Promotion = pricing.LinePromotionIds[i] is { } id ? byId[id] : null;
        }

        _applied = pricing.Applied;
    }

    private void OnChanged()
    {
        ApplyPromotions();

        // Points can never be worth more than what is left to pay (e.g. after removing a line).
        if (PointsToRedeem > MaxRedeemablePoints)
        {
            PointsToRedeem = MaxRedeemablePoints;
        }

        foreach (var group in _lines.GroupBy(l => l.Product.Id))
        {
            var exceeds = group.Sum(l => l.BaseQuantity) > group.First().Product.StockQuantity;
            foreach (var line in group)
            {
                line.ExceedsStock = exceeds;
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The undiscounted line already selling this product in the same unit.</summary>
    private PosCartLine? FindMergeable(PosProductDto product) =>
        _lines.FirstOrDefault(l =>
            l.Product.Id == product.Id && l.Product.UnitFactor == product.UnitFactor && l.Discount is not { IsNone: false });

    private void EnsureOwned(PosCartLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (!_lines.Contains(line))
        {
            throw new InvalidOperationException("The line does not belong to this cart.");
        }
    }

    private static decimal ValidateQuantity(decimal quantity)
    {
        var rounded = Math.Round(quantity, SaleLine.QuantityDecimals, MidpointRounding.AwayFromZero);
        if (rounded <= 0)
        {
            throw new DomainException("sale.quantity", "Số lượng phải lớn hơn 0.");
        }

        if (rounded > 100_000)
        {
            throw new DomainException("sale.quantity", "Số lượng quá lớn.");
        }

        return rounded;
    }

    private static DiscountInput? Normalize(DiscountInput? discount)
    {
        if (discount is null or { IsNone: true })
        {
            return null;
        }

        // Validates the range (0–100%, not negative) with the domain's own rules and messages.
        var domain = discount.ToDomain();
        return new DiscountInput(domain.Kind, domain.Value);
    }
}
