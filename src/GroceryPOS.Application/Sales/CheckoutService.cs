using System.Globalization;
using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Authentication;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Inventory;
using GroceryPOS.Domain.Auditing;
using GroceryPOS.Domain.Catalog;
using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Inventory;
using GroceryPOS.Domain.Partners;
using GroceryPOS.Domain.Promotions;
using GroceryPOS.Domain.Sales;

namespace GroceryPOS.Application.Sales;

public interface ICheckoutService
{
    /// <summary>Creates and completes a sale: invoice number, stock deduction, loyalty earn/redeem, audit.</summary>
    Task<Result<CheckoutReceipt>> CheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken = default);

    /// <summary>Voids a completed sale: returns stock, reverses loyalty points and spend, audits the reason.</summary>
    Task<Result> VoidAsync(int saleId, string reason, CancellationToken cancellationToken = default);
}

/// <summary>
/// POS checkout use case. All validation happens before any product or customer is modified,
/// so a failed checkout never leaves half-applied changes in the unit of work.
/// </summary>
public sealed class CheckoutService : ICheckoutService
{
    private readonly ISaleRepository _sales;
    private readonly IProductRepository _products;
    private readonly IStockMovementRepository _movements;
    private readonly ICustomerRepository _customers;
    private readonly IInvoiceNumberGenerator _invoiceNumbers;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUser _currentUser;
    private readonly IAuditService _audit;
    private readonly TimeProvider _clock;
    private readonly SalesOptions _options;
    private readonly IShiftRepository? _shifts;
    private readonly ICustomerDebtTransactionRepository? _debts;
    private readonly IPromotionRepository? _promotions;
    private readonly IStockLotRepository? _lots;

    /// <param name="debts">Customer debt journal; needed to sell on account (bán ghi nợ) and to void such sales.</param>
    /// <param name="promotions">Promotions (khuyến mãi) applied at checkout; none when not given.</param>
    /// <param name="shifts">
    /// When given and <see cref="SalesOptions.RequireOpenShift"/> is on, the cashier needs an open shift to check out.
    /// </param>
    public CheckoutService(
        ISaleRepository sales,
        IProductRepository products,
        IStockMovementRepository movements,
        ICustomerRepository customers,
        IInvoiceNumberGenerator invoiceNumbers,
        IUnitOfWork unitOfWork,
        ICurrentUser currentUser,
        IAuditService audit,
        TimeProvider clock,
        SalesOptions? options = null,
        IShiftRepository? shifts = null,
        ICustomerDebtTransactionRepository? debts = null,
        IPromotionRepository? promotions = null,
        IStockLotRepository? lots = null)
    {
        _sales = sales;
        _lots = lots;
        _promotions = promotions;
        _debts = debts;
        _products = products;
        _movements = movements;
        _customers = customers;
        _invoiceNumbers = invoiceNumbers;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _audit = audit;
        _clock = clock;
        _options = options ?? SalesOptions.Default;
        _shifts = shifts;
    }

    public async Task<Result<CheckoutReceipt>> CheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (_currentUser.Session is not { } session)
        {
            return AuthErrors.NotAuthenticated;
        }

        if (!_currentUser.HasPermission(Permissions.SalesCreate))
        {
            return Error.Forbidden();
        }

        if (request.HasDiscounts && !_currentUser.HasPermission(Permissions.SalesDiscount))
        {
            return SaleErrors.DiscountNotAllowed;
        }

        if (request.Lines.Count == 0)
        {
            return SaleErrors.EmptyCart;
        }

        if (request.OnAccountAmount > 0)
        {
            if (!_currentUser.HasPermission(Permissions.SalesOnCredit))
            {
                return SaleErrors.OnAccountNotAllowed;
            }

            if (_debts is null)
            {
                return SaleErrors.OnAccountUnavailable;
            }
        }

        if (request.Payments.Count == 0 && request.OnAccountAmount <= 0)
        {
            return SaleErrors.NoPayment;
        }

        if (_options.RequireOpenShift && _shifts is not null
            && await _shifts.GetOpenByUserAsync(session.UserId, cancellationToken) is null)
        {
            return SaleErrors.NoOpenShift;
        }

        var productIds = request.Lines.Select(l => l.ProductId).Distinct().ToList();
        var products = (await _products.GetByIdsAsync(productIds, cancellationToken)).ToDictionary(p => p.Id);
        if (productIds.FirstOrDefault(id => !products.ContainsKey(id)) is var missing and > 0)
        {
            return SaleErrors.ProductNotFound(missing);
        }

        Customer? customer = null;
        if (request.CustomerId is { } customerId)
        {
            customer = await _customers.GetByIdAsync(customerId, cancellationToken);
            if (customer is null)
            {
                return SaleErrors.CustomerNotFound;
            }
        }

        var now = _clock.GetUtcNow();
        var promotions = await LoadPromotionsAsync(now, cancellationToken);
        Sale sale;
        try
        {
            sale = await BuildSaleAsync(request, products, customer, promotions, session.UserId, now, cancellationToken);
            if (request.ExpectedTotal is { } shown && shown != sale.Total)
            {
                return SaleErrors.TotalChanged(shown, sale.Total);
            }

            EnsureStockAvailable(sale, products);
            sale.Complete(now, _options.Loyalty);
            if (sale.IsOnAccount)
            {
                // Checked against the debt as stored now, before anything is changed.
                customer!.EnsureCanCharge(sale.OnAccountAmount);
            }
        }
        catch (DomainException ex)
        {
            return SaleErrors.From(ex);
        }

        var quantities = QuantitiesByProduct(sale);
        var lots = await LotBook.LoadAsync(_lots, quantities.Keys, cancellationToken);

        // Everything below is guaranteed to succeed: apply side effects.
        foreach (var (productId, quantity) in quantities)
        {
            var movement = StockMovement.Apply(
                products[productId], StockMovementType.Sale, -quantity, now, session.UserId, sale.Code, allowNegative: true);
            lots.Consume(movement);
            _movements.Add(movement);
        }

        if (customer is not null)
        {
            if (sale.PointsRedeemed > 0)
            {
                customer.RedeemPoints(sale.PointsRedeemed, _options.Loyalty);
            }

            customer.RecordPurchase(sale.Total, _options.Loyalty);
            if (sale.IsOnAccount)
            {
                _debts!.Add(CustomerDebtTransaction.Charge(customer, sale.OnAccountAmount, now, session.UserId, sale.Code));
            }
        }

        _sales.Add(sale);
        _audit.Record(AuditActions.SaleCompleted, nameof(Sale), sale.Code, DescribeSale(sale));
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var lowStock = productIds
            .Select(id => products[id])
            .Where(p => p.IsLowStock)
            .Select(p => new LowStockAlert(p.Id, p.Code, p.Name, p.StockQuantity, p.MinStockLevel))
            .ToList();

        return new CheckoutReceipt(
            sale.Id,
            sale.Code,
            now,
            sale.Total,
            sale.AmountPaid,
            sale.ChangeDue,
            sale.TotalDiscount,
            sale.VatTotal,
            sale.PointsEarned,
            sale.PointsRedeemed,
            customer?.LoyaltyPoints,
            lowStock,
            sale.OnAccountAmount,
            sale.IsOnAccount ? customer!.DebtBalance : null,
            sale.PromotionDiscountTotal);
    }

    public async Task<Result> VoidAsync(int saleId, string reason, CancellationToken cancellationToken = default)
    {
        if (_currentUser.Session is not { } session)
        {
            return AuthErrors.NotAuthenticated;
        }

        if (!_currentUser.HasPermission(Permissions.SalesVoid))
        {
            return Error.Forbidden("Bạn không có quyền hủy hóa đơn.");
        }

        var sale = await _sales.GetByIdAsync(saleId, cancellationToken);
        if (sale is null)
        {
            return SaleErrors.SaleNotFound;
        }

        // The cash handed back comes out of a drawer, and a shift counts voids by the user who made them: without an
        // open shift that money would be missing from every count (the cashier who took it would be short).
        if (sale.Status == SaleStatus.Completed && sale.CashPaid - sale.ChangeDue > 0
            && _options.RequireOpenShift && _shifts is not null
            && await _shifts.GetOpenByUserAsync(session.UserId, cancellationToken) is null)
        {
            return SaleErrors.NoOpenShiftForCashVoid;
        }

        var now = _clock.GetUtcNow();
        try
        {
            sale.Void(now, session.UserId, reason);
        }
        catch (DomainException ex)
        {
            return SaleErrors.From(ex);
        }

        var quantities = QuantitiesByProduct(sale);
        var products = (await _products.GetByIdsAsync(quantities.Keys, cancellationToken)).ToDictionary(p => p.Id);
        var lots = await LotBook.LoadAsync(_lots, quantities.Keys, cancellationToken);

        // Everything the sale took from lots goes back to them (a voided sale has no returns).
        var taken = await LotBook.ReturnableAsync(_lots, sale.Code, [], cancellationToken);
        foreach (var (productId, quantity) in quantities)
        {
            // A product deleted since the sale simply gets no stock back.
            if (products.TryGetValue(productId, out var product))
            {
                var movement = StockMovement.Apply(
                    product, StockMovementType.SaleVoid, quantity, now, session.UserId, sale.Code, allowNegative: true);
                lots.Restore(movement, taken);
                _movements.Add(movement);
            }
        }

        var debtNote = string.Empty;
        if (sale.CustomerId is { } customerId
            && await _customers.GetByIdAsync(customerId, cancellationToken) is { } customer)
        {
            customer.ReverseSale(sale.Total, sale.PointsEarned, sale.PointsRedeemed);
            if (sale.OnAccountOutstanding > 0 && _debts is not null)
            {
                var reversed = CustomerDebtTransaction.Reverse(
                    customer, CustomerDebtKind.SaleVoid, sale.OnAccountOutstanding, now, session.UserId, sale.Code, sale.VoidReason);
                if (reversed is not null)
                {
                    _debts.Add(reversed);
                }

                var removed = -(reversed?.Amount ?? 0);
                debtNote = $", trừ công nợ {Vnd.Format(removed)}";
                if (removed < sale.OnAccountOutstanding)
                {
                    // The customer had already paid part of this invoice's debt: that money is owed back to them.
                    debtNote += $" (khách đã trả trước {Vnd.Format(sale.OnAccountOutstanding - removed)} – cần hoàn lại cho khách)";
                }
            }
        }

        _audit.Record(AuditActions.SaleVoided, nameof(Sale), sale.Code, $"{DescribeSale(sale)}{debtNote} – Lý do: {sale.VoidReason}");
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    /// <summary>The promotions running today (store calendar); the sale checks their days and hours itself.</summary>
    private async Task<IReadOnlyList<PromotionRule>> LoadPromotionsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (_promotions is null)
        {
            return Array.Empty<PromotionRule>();
        }

        var today = StoreCalendar.DateOf(now, _options.StoreUtcOffset);
        return (await _promotions.ListOnDateAsync(today, cancellationToken))
            .Where(p => !p.IsStopped && p.Schedule.IncludesDate(today))
            .OrderBy(p => p.Id)
            .Select(p => p.ToRule())
            .ToList();
    }

    private async Task<Sale> BuildSaleAsync(
        CheckoutRequest request,
        IReadOnlyDictionary<int, Product> products,
        Customer? customer,
        IReadOnlyList<PromotionRule> promotions,
        int cashierId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var code = await _invoiceNumbers.NextAsync(now, cancellationToken);
        var sale = new Sale(code, cashierId, now);

        foreach (var input in request.Lines)
        {
            var product = products[input.ProductId];
            ProductUnit? unit = null;
            if (input.Unit is { } unitName && !ProductUnit.SameName(unitName, product.Unit))
            {
                unit = product.FindUnit(unitName)
                    ?? throw new DomainException(
                        "sale.unit", $"\"{product.Name}\" không còn bán theo \"{unitName}\". Xóa dòng này rồi quét lại sản phẩm.");
            }

            var line = sale.AddItem(product, input.Quantity, unit);
            if (input.Discount is { IsNone: false } discount)
            {
                // A discounted line is never merged into: AddItem only merges into undiscounted lines.
                sale.SetLineDiscount(line, discount.ToDomain());
            }
        }

        // Before the invoice discount and points, which come off the promoted amount.
        sale.ApplyPromotions(promotions, now.ToOffset(_options.StoreUtcOffset).DateTime);

        if (request.InvoiceDiscount is { IsNone: false } invoiceDiscount)
        {
            sale.SetInvoiceDiscount(invoiceDiscount.ToDomain());
        }

        if (customer is not null)
        {
            sale.AttachCustomer(customer);
            if (request.PointsToRedeem > 0)
            {
                sale.RedeemPoints(request.PointsToRedeem, _options.Loyalty);
            }
        }
        else if (request.PointsToRedeem > 0)
        {
            throw new DomainException("sale.points", "Vui lòng chọn khách hàng trước khi đổi điểm.");
        }

        sale.SetNote(request.Note);
        foreach (var payment in request.Payments)
        {
            sale.AddPayment(payment.Method, payment.Amount, payment.Reference);
        }

        if (request.OnAccountAmount != 0)
        {
            sale.ChargeToAccount(request.OnAccountAmount);
        }

        return sale;
    }

    private void EnsureStockAvailable(Sale sale, IReadOnlyDictionary<int, Product> products)
    {
        if (_options.AllowNegativeStock)
        {
            return;
        }

        foreach (var (productId, quantity) in QuantitiesByProduct(sale))
        {
            var product = products[productId];
            if (product.StockQuantity < quantity)
            {
                throw new DomainException(
                    "product.stock",
                    $"Không đủ tồn kho cho \"{product.Name}\" (còn {product.StockQuantity.ToString("0.###", Vnd.Culture)} {product.Unit}).");
            }
        }
    }

    /// <summary>Stock to move per product, in base units (a "thùng" line counts as its 24 lon).</summary>
    private static Dictionary<int, decimal> QuantitiesByProduct(Sale sale) =>
        sale.Lines.GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.Sum(l => l.BaseQuantity));

    private static string DescribeSale(Sale sale) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"Tổng {Vnd.Format(sale.Total)}, {sale.Lines.Count} dòng, giảm {Vnd.Format(sale.TotalDiscount)}")
        + (sale.PromotionDiscountTotal > 0
            ? $" (khuyến mãi {Vnd.Format(sale.PromotionDiscountTotal)}: {string.Join(", ", sale.PromotionSummary().Select(p => p.Code))})"
            : string.Empty)
        + (sale.IsOnAccount ? $", ghi nợ {Vnd.Format(sale.OnAccountAmount)}" : string.Empty);
}
