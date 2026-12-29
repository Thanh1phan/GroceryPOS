using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Partners;
using GroceryPOS.Domain.Promotions;

namespace GroceryPOS.Domain.Sales;

/// <summary>
/// A sales invoice (hóa đơn bán hàng). Built at the counter while <see cref="SaleStatus.Draft"/>,
/// then completed once fully paid. All amounts are VND, VAT-inclusive.
/// <para>
/// Amount pipeline: Σ line gross → line discounts and promotions → <see cref="Subtotal"/> → invoice discount →
/// loyalty points → <see cref="Total"/>. Invoice-level discounts are allocated back to lines
/// (largest remainder) so per-line VAT and profit stay exact.
/// </para>
/// Stock and customer points are applied by the application layer when the sale completes.
/// </summary>
public sealed class Sale : AuditableEntity
{
    private readonly List<SaleLine> _lines = new();
    private readonly List<Payment> _payments = new();

    // Promotions running at the till while the sale is a draft (not stored: the result is kept on the lines).
    private IReadOnlyList<PromotionRule>? _promotionRules;
    private DateTime _promotionMoment;

    private Sale()
    {
    }

    public Sale(string code, int cashierId, DateTimeOffset createdAt)
    {
        Code = Guard.NotEmpty(code, "sale.code", "Số hóa đơn không được để trống", 32).ToUpperInvariant();
        if (cashierId <= 0)
        {
            throw new DomainException("sale.cashier", "Thiếu thông tin thu ngân.");
        }

        CashierId = cashierId;
        SaleDate = createdAt;
        Status = SaleStatus.Draft;
        InvoiceDiscount = Discount.None;
    }

    public string Code { get; private set; } = string.Empty;
    public DateTimeOffset SaleDate { get; private set; }
    public int CashierId { get; private set; }
    public int? CustomerId { get; private set; }
    public Customer? Customer { get; private set; }
    public SaleStatus Status { get; private set; }
    public string? Note { get; private set; }

    public Discount InvoiceDiscount { get; private set; } = Discount.None;
    public int PointsRedeemed { get; private set; }
    public decimal PointsDiscountAmount { get; private set; }
    public int PointsEarned { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }
    public DateTimeOffset? VoidedAt { get; private set; }
    public int? VoidedBy { get; private set; }
    public string? VoidReason { get; private set; }

    /// <summary>Points earned on this sale that have since been taken back by customer returns.</summary>
    public int PointsReversed { get; private set; }

    /// <summary>True once redeemed points were given back because the whole invoice was returned.</summary>
    public bool RedeemedPointsRestored { get; private set; }

    /// <summary>Ghi nợ: part of <see cref="Total"/> put on the customer's account instead of paid.</summary>
    public decimal OnAccountAmount { get; private set; }

    /// <summary>Part of <see cref="OnAccountAmount"/> already settled by refunds of customer returns.</summary>
    public decimal OnAccountReturned { get; private set; }

    /// <summary>On-account part of this invoice that returns can still be set against.</summary>
    public decimal OnAccountOutstanding => OnAccountAmount - OnAccountReturned;

    public bool IsOnAccount => OnAccountAmount > 0;

    public IReadOnlyList<SaleLine> Lines => _lines;
    public IReadOnlyList<Payment> Payments => _payments;

    public bool IsDraft => Status == SaleStatus.Draft;
    public bool IsEmpty => _lines.Count == 0;
    public decimal TotalQuantity => _lines.Sum(l => l.Quantity);

    /// <summary>Σ line gross amounts (price × quantity).</summary>
    public decimal GrossAmount => _lines.Sum(l => l.GrossAmount);

    public decimal LineDiscountTotal => _lines.Sum(l => l.LineDiscountAmount);

    /// <summary>Everything taken off by promotions (khuyến mãi).</summary>
    public decimal PromotionDiscountTotal => _lines.Sum(l => l.PromotionDiscount);

    /// <summary>Amount after line discounts, before invoice-level discounts.</summary>
    public decimal Subtotal => _lines.Sum(l => l.NetAmount);

    public decimal InvoiceDiscountAmount => InvoiceDiscount.AmountOn(Subtotal);

    /// <summary>All discounts combined (line + invoice + points).</summary>
    public decimal TotalDiscount => GrossAmount - Total;

    /// <summary>Amount the customer must pay.</summary>
    public decimal Total => Math.Max(0, Subtotal - InvoiceDiscountAmount - PointsDiscountAmount);

    public decimal AmountPaid => _payments.Sum(p => p.Amount);
    public decimal CashPaid => _payments.Where(p => p.Method == PaymentMethod.Cash).Sum(p => p.Amount);
    public decimal NonCashPaid => AmountPaid - CashPaid;

    /// <summary>Amount still to be paid or put on account (0 when settled).</summary>
    public decimal AmountDue => Math.Max(0, Total - AmountPaid - OnAccountAmount);

    /// <summary>Tiền thừa trả khách – change is only ever given back in cash (never on a sale on account).</summary>
    public decimal ChangeDue => Math.Max(0, AmountPaid + OnAccountAmount - Total);

    /// <summary>Total refunded through customer returns.</summary>
    public decimal RefundedTotal => _lines.Sum(l => l.RefundedAmount);

    public bool HasReturns => _lines.Any(l => l.ReturnedBaseQuantity > 0);

    public bool IsFullyReturned => _lines.Count > 0 && _lines.All(l => l.IsFullyReturned);

    /// <summary>Revenue kept after returns.</summary>
    public decimal NetTotal => Total - RefundedTotal;

    public decimal VatTotal => _lines.Sum(l => l.VatAmount);
    public decimal CostTotal => _lines.Sum(l => l.CostAmount);
    public decimal Profit => _lines.Sum(l => l.Profit);

    /// <summary>
    /// Adds a product, merging into an existing undiscounted line for the same product, unit and price.
    /// <paramref name="unit"/> is one of the product's conversion units (null = base unit).
    /// </summary>
    public SaleLine AddItem(Product product, decimal quantity = 1, ProductUnit? unit = null)
    {
        ArgumentNullException.ThrowIfNull(product);
        EnsureDraft();
        if (product.IsTransient)
        {
            throw new DomainException("sale.product", "Sản phẩm chưa được lưu.");
        }

        if (!product.IsActive)
        {
            throw new DomainException("sale.product", $"Sản phẩm \"{product.Name}\" đã ngừng kinh doanh.");
        }

        if (unit is not null && !product.Units.Contains(unit))
        {
            throw new DomainException("sale.unit", $"\"{product.Name}\" không bán theo đơn vị \"{unit.Name}\".");
        }

        var existing = _lines.FirstOrDefault(l =>
            l.ProductId == product.Id && l.Discount.IsNone
            && l.UnitFactor == (unit?.Factor ?? 1)
            && l.UnitPrice == (unit?.SellPrice ?? product.SellPrice));
        if (existing is not null)
        {
            existing.SetQuantity(existing.Quantity + quantity);
            Recalculate();
            return existing;
        }

        var line = new SaleLine(product, quantity, unit);
        _lines.Add(line);
        Recalculate();
        return line;
    }

    public void ChangeQuantity(SaleLine line, decimal quantity)
    {
        EnsureDraft();
        EnsureOwned(line);
        line.SetQuantity(quantity);
        Recalculate();
    }

    public void RemoveLine(SaleLine line)
    {
        EnsureDraft();
        EnsureOwned(line);
        _lines.Remove(line);
        Recalculate();
    }

    public void SetLineDiscount(SaleLine line, Discount discount)
    {
        EnsureDraft();
        EnsureOwned(line);
        line.SetDiscount(discount);
        Recalculate();
    }

    /// <summary>
    /// Prices the draft with the promotions running at <paramref name="storeLocalNow"/> (store clock). From then on every
    /// change to the lines prices them again, exactly like the till's cart: a line with a manual discount gets no
    /// promotion, lon and thùng of a product count together, each product takes the promotion that saves most.
    /// </summary>
    public void ApplyPromotions(IReadOnlyList<PromotionRule> rules, DateTime storeLocalNow)
    {
        ArgumentNullException.ThrowIfNull(rules);
        EnsureDraft();
        _promotionRules = rules;
        _promotionMoment = storeLocalNow;
        Recalculate();
    }

    /// <summary>The promotions on this invoice with what each took off, in the order of their first line.</summary>
    public IReadOnlyList<SalePromotionSummary> PromotionSummary() =>
        _lines
            .Where(l => l.PromotionId is not null)
            .GroupBy(l => l.PromotionId!.Value)
            .Select(g => new SalePromotionSummary(
                g.Key, g.First().PromotionCode ?? string.Empty, g.First().PromotionName ?? string.Empty, g.Sum(l => l.PromotionDiscount)))
            .Where(p => p.Discount > 0)
            .ToList();

    public void SetInvoiceDiscount(Discount discount)
    {
        EnsureDraft();
        InvoiceDiscount = discount ?? Discount.None;
        Recalculate();
    }

    public void AttachCustomer(Customer customer)
    {
        ArgumentNullException.ThrowIfNull(customer);
        EnsureDraft();
        if (!customer.IsActive)
        {
            throw new DomainException("sale.customer", "Khách hàng đã ngừng hoạt động.");
        }

        if (CustomerId != customer.Id)
        {
            ClearPointsRedemption();
            OnAccountAmount = 0;
        }

        Customer = customer;
        CustomerId = customer.Id;
    }

    public void DetachCustomer()
    {
        EnsureDraft();
        ClearPointsRedemption();
        OnAccountAmount = 0;
        Customer = null;
        CustomerId = null;
    }

    /// <summary>
    /// Reserves loyalty points as a discount on this sale. Points are deducted from the customer
    /// by the application layer when the sale completes.
    /// </summary>
    public void RedeemPoints(int points, LoyaltyPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        EnsureDraft();
        if (CustomerId is null)
        {
            throw new DomainException("sale.points", "Vui lòng chọn khách hàng trước khi đổi điểm.");
        }

        if (points < 0)
        {
            throw new DomainException("sale.points", "Số điểm đổi không hợp lệ.");
        }

        if (Customer is not null && points > Customer.LoyaltyPoints)
        {
            throw new DomainException("sale.points", $"Khách hàng chỉ có {Customer.LoyaltyPoints} điểm.");
        }

        var value = Money.Round(policy.ValueOf(points));
        if (value > Subtotal - InvoiceDiscountAmount)
        {
            throw new DomainException("sale.points", "Giá trị điểm đổi vượt quá số tiền hóa đơn.");
        }

        PointsRedeemed = points;
        PointsDiscountAmount = value;
        Recalculate();
    }

    public void ClearPointsRedemption()
    {
        EnsureDraft();
        PointsRedeemed = 0;
        PointsDiscountAmount = 0;
        Recalculate();
    }

    public void SetNote(string? note) => Note = Guard.Optional(note, 500);

    public Payment AddPayment(PaymentMethod method, decimal amount, string? reference = null)
    {
        EnsureDraft();
        var payment = new Payment(method, amount, reference);
        _payments.Add(payment);
        return payment;
    }

    /// <summary>
    /// Puts <paramref name="amount"/> of the total on the attached customer's account (bán ghi nợ); 0 removes it.
    /// The credit limit is checked by the application layer against the customer's current debt.
    /// </summary>
    public void ChargeToAccount(decimal amount)
    {
        EnsureDraft();
        if (amount < 0 || amount != Money.Round(amount))
        {
            throw new DomainException("sale.on_account", "Số tiền ghi nợ phải là số nguyên đồng, không âm.");
        }

        if (amount > 0 && CustomerId is null)
        {
            throw new DomainException("sale.on_account", "Vui lòng chọn khách hàng trước khi ghi nợ.");
        }

        OnAccountAmount = amount;
    }

    public void ClearPayments()
    {
        EnsureDraft();
        _payments.Clear();
    }

    /// <summary>Finalizes the sale. Requires at least one line and full payment; non-cash tenders cannot exceed the total.</summary>
    public void Complete(DateTimeOffset now, LoyaltyPolicy loyalty)
    {
        ArgumentNullException.ThrowIfNull(loyalty);
        EnsureDraft();
        if (IsEmpty)
        {
            throw new DomainException("sale.empty", "Hóa đơn chưa có sản phẩm.");
        }

        if (PointsDiscountAmount > Subtotal - InvoiceDiscountAmount)
        {
            throw new DomainException("sale.points", "Giá trị điểm đổi vượt quá số tiền hóa đơn. Vui lòng đổi lại điểm.");
        }

        if (OnAccountAmount > 0)
        {
            if (CustomerId is null)
            {
                throw new DomainException("sale.on_account", "Vui lòng chọn khách hàng trước khi ghi nợ.");
            }

            if (OnAccountAmount > Total)
            {
                throw new DomainException("sale.on_account", $"Số tiền ghi nợ vượt quá tổng hóa đơn ({Money.Format(Total)}).");
            }

            if (AmountPaid + OnAccountAmount > Total)
            {
                throw new DomainException(
                    "sale.on_account",
                    $"Hóa đơn ghi nợ không trả tiền thừa: khách trả {Money.Format(AmountPaid)} + ghi nợ {Money.Format(OnAccountAmount)} phải bằng {Money.Format(Total)}.");
            }
        }

        if (AmountPaid + OnAccountAmount < Total)
        {
            throw new DomainException("sale.unpaid", $"Khách còn thiếu {AmountDue:#,0} ₫.");
        }

        if (NonCashPaid > Total)
        {
            throw new DomainException("sale.overpaid", "Số tiền chuyển khoản/thẻ không được vượt quá tổng tiền hóa đơn.");
        }

        Recalculate();
        PointsEarned = CustomerId is null ? 0 : loyalty.PointsFor(Total);
        Status = SaleStatus.Completed;
        CompletedAt = now;
    }

    /// <summary>Cancels a completed sale (manager action). Stock and points are reversed by the application layer.</summary>
    public void Void(DateTimeOffset now, int userId, string reason)
    {
        if (Status != SaleStatus.Completed)
        {
            throw new DomainException("sale.void", "Chỉ có thể hủy hóa đơn đã hoàn tất.");
        }

        if (HasReturns)
        {
            // Voiding would restock and refund the already returned goods a second time.
            throw new DomainException("sale.void", "Hóa đơn đã có phiếu trả hàng, không thể hủy. Vui lòng lập phiếu trả cho phần còn lại.");
        }

        VoidReason = Guard.NotEmpty(reason, "sale.void_reason", "Vui lòng nhập lý do hủy hóa đơn", 500);
        VoidedBy = userId;
        VoidedAt = now;
        Status = SaleStatus.Voided;
    }

    /// <summary>
    /// Records returned quantities (see <see cref="SaleReturn.Create"/>) and works out the loyalty effect:
    /// earned points are taken back in proportion to the refunded share of the total, and redeemed points
    /// are given back only when the whole invoice has been returned.
    /// </summary>
    internal (IReadOnlyList<decimal> Refunds, int PointsReversed, int PointsRestored) RegisterReturn(
        IReadOnlyList<(SaleLine Line, decimal Quantity, string? BaseUnit)> items)
    {
        if (Status != SaleStatus.Completed)
        {
            throw new DomainException(
                "return.sale",
                Status == SaleStatus.Voided ? "Hóa đơn đã bị hủy, không thể trả hàng." : "Hóa đơn chưa hoàn tất.");
        }

        if (items.Count == 0)
        {
            throw new DomainException("return.empty", "Vui lòng chọn sản phẩm cần trả.");
        }

        // Check every item before touching any line, so a rejected return changes nothing.
        foreach (var (line, _, _) in items)
        {
            EnsureOwned(line);
        }

        if (items.GroupBy(i => i.Line).FirstOrDefault(g => g.Count() > 1) is { } duplicate)
        {
            throw new DomainException("return.duplicate", $"\"{duplicate.Key.ProductName}\" bị chọn trả nhiều lần.");
        }

        var baseQuantities = items.Select(i => i.Line.EnsureReturnable(i.Quantity, i.BaseUnit)).ToList();
        var refunds = items.Select((i, index) => i.Line.RegisterReturnBase(baseQuantities[index])).ToList();

        var fullyReturned = IsFullyReturned;
        var targetReversed = fullyReturned || Total == 0
            ? PointsEarned
            : (int)Math.Floor(PointsEarned * RefundedTotal / Total);
        var reversed = Math.Max(0, targetReversed - PointsReversed);
        PointsReversed += reversed;

        var restored = 0;
        if (fullyReturned && !RedeemedPointsRestored)
        {
            restored = PointsRedeemed;
            RedeemedPointsRestored = true;
        }

        return (refunds, reversed, restored);
    }

    /// <summary>
    /// Sets up to <paramref name="maxAmount"/> of a return's refund against the unpaid on-account part of this invoice;
    /// returns the amount applied.
    /// </summary>
    internal decimal RegisterDebtOffset(decimal maxAmount)
    {
        var applied = Math.Max(0, Math.Min(maxAmount, OnAccountOutstanding));
        OnAccountReturned += applied;
        return applied;
    }

    /// <summary>VAT summary per rate for the receipt and the VAT report.</summary>
    public IReadOnlyList<VatSummary> VatBreakdown() =>
        _lines
            .GroupBy(l => l.VatRate)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var amount = g.Sum(l => l.FinalAmount);
                var vat = g.Sum(l => l.VatAmount);
                return new VatSummary(g.Key, amount, vat, amount - vat);
            })
            .ToList();

    /// <summary>Spreads invoice discount + points over lines in proportion to their net amount.</summary>
    private void Recalculate()
    {
        if (_promotionRules is not null && IsDraft)
        {
            var pricing = PromotionEngine.Apply(
                _lines.Select(l => new PricingLine(l.ProductId, l.BaseQuantity, l.GrossAmount, !l.Discount.IsNone)).ToList(),
                _promotionRules,
                _promotionMoment);
            var byId = pricing.Applied.ToDictionary(a => a.PromotionId);
            for (var i = 0; i < _lines.Count; i++)
            {
                var applied = pricing.LinePromotionIds[i] is { } id ? byId[id] : null;
                _lines[i].SetPromotion(pricing.LineDiscounts[i], applied?.PromotionId, applied?.Code, applied?.Name);
            }
        }

        var invoiceLevel = Math.Min(Subtotal, InvoiceDiscountAmount + PointsDiscountAmount);
        var shares = Money.Allocate(invoiceLevel, _lines.Select(l => l.NetAmount).ToList());
        for (var i = 0; i < _lines.Count; i++)
        {
            _lines[i].SetAllocatedDiscount(shares[i]);
        }
    }

    private void EnsureDraft()
    {
        if (!IsDraft)
        {
            throw new DomainException("sale.locked", "Hóa đơn đã hoàn tất, không thể chỉnh sửa.");
        }
    }

    private void EnsureOwned(SaleLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (!_lines.Contains(line))
        {
            throw new DomainException("sale.line", "Dòng hàng không thuộc hóa đơn này.");
        }
    }
}

/// <summary>A promotion on an invoice and the total it took off.</summary>
public sealed record SalePromotionSummary(int PromotionId, string Code, string Name, decimal Discount);

/// <summary>Per-VAT-rate totals: amount including VAT, VAT portion and amount excluding VAT.</summary>
public sealed record VatSummary(decimal VatRate, decimal AmountInclVat, decimal VatAmount, decimal AmountExclVat);
