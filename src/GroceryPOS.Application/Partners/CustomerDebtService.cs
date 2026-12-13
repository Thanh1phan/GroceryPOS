using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Authentication;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Sales;
using GroceryPOS.Domain.Auditing;
using GroceryPOS.Domain.Common;
using GroceryPOS.Domain.Identity;
using GroceryPOS.Domain.Partners;
using GroceryPOS.Domain.Sales;
using GroceryPOS.Domain.Shifts;

namespace GroceryPOS.Application.Partners;

public interface ICustomerDebtService
{
    /// <summary>Credit position of one customer (for the POS and the customer screen).</summary>
    Task<Result<CustomerCreditDto>> GetCreditAsync(int customerId, CancellationToken cancellationToken = default);

    /// <summary>Sets the credit limit (0 = no selling on account). Requires <c>customers.credit</c>.</summary>
    Task<Result<CustomerCreditDto>> SetCreditLimitAsync(int customerId, decimal limit, CancellationToken cancellationToken = default);

    /// <summary>Customers who owe money, largest debt first, optionally filtered by name/phone/code.</summary>
    Task<Result<CustomerReceivablesDto>> ListReceivablesAsync(string? search = null, CancellationToken cancellationToken = default);

    /// <summary>Collects debt (phiếu thu <c>PT{yyMMdd}-{0001}</c>); cash goes into the cashier's open shift. Requires <c>customers.collect</c>.</summary>
    Task<Result<CustomerPaymentDto>> CollectAsync(CustomerPaymentRequest request, CancellationToken cancellationToken = default);

    /// <summary>Cancels a mistaken collection; the debt comes back. Requires <c>customers.credit</c>.</summary>
    Task<Result<CustomerPaymentDto>> CancelPaymentAsync(int paymentId, string? reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Raises (positive) or lowers (negative) the debt with a reason – nợ cũ from the paper notebook or a correction.
    /// Requires <c>customers.credit</c>.
    /// </summary>
    Task<Result<CustomerCreditDto>> AdjustDebtAsync(int customerId, decimal change, string? reason, CancellationToken cancellationToken = default);

    /// <summary>Collections in a period (cancelled ones included), newest first.</summary>
    Task<Result<IReadOnlyList<CustomerPaymentDto>>> SearchPaymentsAsync(CustomerDebtFilter filter, CancellationToken cancellationToken = default);

    /// <summary>Debt ledger of one customer for [<paramref name="from"/>, <paramref name="to"/>) with opening, running and closing balances.</summary>
    Task<Result<CustomerDebtLedgerDto>> GetLedgerAsync(int customerId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);
}

/// <summary>
/// Customer receivables (công nợ khách hàng – bán ghi nợ / ghi sổ): credit limits, collections, adjustments and the
/// debt ledger. Every change to a customer's debt is written to the <see cref="CustomerDebtTransaction"/> journal.
/// </summary>
public sealed class CustomerDebtService : ICustomerDebtService
{
    public const string CodePrefix = "PT";

    private readonly ICustomerRepository _customers;
    private readonly ICustomerPaymentRepository _payments;
    private readonly ICustomerDebtTransactionRepository _journal;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUser _currentUser;
    private readonly IAuditService _audit;
    private readonly TimeProvider _clock;
    private readonly SalesOptions _options;
    private readonly IShiftRepository? _shifts;

    public CustomerDebtService(
        ICustomerRepository customers,
        ICustomerPaymentRepository payments,
        ICustomerDebtTransactionRepository journal,
        IUnitOfWork unitOfWork,
        ICurrentUser currentUser,
        IAuditService audit,
        TimeProvider clock,
        SalesOptions? options = null,
        IShiftRepository? shifts = null)
    {
        _customers = customers;
        _payments = payments;
        _journal = journal;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _audit = audit;
        _clock = clock;
        _options = options ?? SalesOptions.Default;
        _shifts = shifts;
    }

    public async Task<Result<CustomerCreditDto>> GetCreditAsync(int customerId, CancellationToken cancellationToken = default)
    {
        if (_currentUser.Session is null)
        {
            return AuthErrors.NotAuthenticated;
        }

        if (!HasAny(Permissions.CustomersView, Permissions.SalesCreate, Permissions.CustomerDebtCollect, Permissions.CustomerCreditManage))
        {
            return CustomerDebtErrors.ViewForbidden;
        }

        var customer = await _customers.GetByIdAsync(customerId, cancellationToken);
        return customer is null ? PartnerErrors.CustomerNotFound(customerId) : CustomerCreditDto.From(customer);
    }

    public async Task<Result<CustomerCreditDto>> SetCreditLimitAsync(int customerId, decimal limit, CancellationToken cancellationToken = default)
    {
        if (AuthorizeCredit() is { } denied)
        {
            return denied;
        }

        var customer = await _customers.GetByIdAsync(customerId, cancellationToken);
        if (customer is null)
        {
            return PartnerErrors.CustomerNotFound(customerId);
        }

        var before = customer.CreditLimit;
        try
        {
            customer.SetCreditLimit(limit);
        }
        catch (DomainException ex)
        {
            return SaleErrors.From(ex);
        }

        if (before != customer.CreditLimit)
        {
            _audit.Record(
                AuditActions.CustomerCreditLimitChanged,
                nameof(Customer),
                customer.Code,
                $"{customer.Name}: hạn mức ghi nợ {Vnd.Format(before)} → {Vnd.Format(customer.CreditLimit)}, đang nợ {Vnd.Format(customer.DebtBalance)}");
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return CustomerCreditDto.From(customer);
    }

    public async Task<Result<CustomerReceivablesDto>> ListReceivablesAsync(string? search = null, CancellationToken cancellationToken = default)
    {
        if (AuthorizeView() is { } denied)
        {
            return denied;
        }

        var debtors = (await _customers.ListAsync(cancellationToken))
            .Where(c => c.DebtBalance > 0)
            .Where(c => string.IsNullOrWhiteSpace(search) || SearchText.Matches(search, c.Name, c.Code, c.Phone))
            .ToList();
        var lastActivity = await _journal.GetLastActivityAsync(debtors.Select(c => c.Id).ToList(), cancellationToken);

        var items = debtors
            .OrderByDescending(c => c.DebtBalance)
            .ThenBy(c => c.Name, StringComparer.Create(Vnd.Culture, ignoreCase: true))
            .Select(c => new CustomerReceivableDto(
                c.Id, c.Code, c.Name, c.Phone, c.DebtBalance, c.CreditLimit, lastActivity.TryGetValue(c.Id, out var at) ? at : null))
            .ToList();
        return new CustomerReceivablesDto(items, items.Sum(i => i.DebtBalance), items.Count(i => i.IsOverLimit));
    }

    public async Task<Result<CustomerPaymentDto>> CollectAsync(CustomerPaymentRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_currentUser.Session is not { } session)
        {
            return AuthErrors.NotAuthenticated;
        }

        if (!HasAny(Permissions.CustomerDebtCollect, Permissions.CustomerCreditManage))
        {
            return CustomerDebtErrors.CollectForbidden;
        }

        var customer = await _customers.GetByIdAsync(request.CustomerId, cancellationToken);
        if (customer is null)
        {
            return PartnerErrors.CustomerNotFound(request.CustomerId);
        }

        if (customer.DebtBalance <= 0)
        {
            return CustomerDebtErrors.NoDebt;
        }

        if (request.ExpectedDebt is { } seen && seen != customer.DebtBalance)
        {
            return CustomerDebtErrors.DebtChanged(seen, customer.DebtBalance);
        }

        // Cash goes into the drawer, so it is recorded on the cashier's open shift (as a pay-in) to keep the count right.
        Shift? shift = null;
        if (request.Method == PaymentMethod.Cash && _shifts is not null)
        {
            shift = await _shifts.GetOpenByUserAsync(session.UserId, cancellationToken);
            if (shift is null && _options.RequireOpenShift)
            {
                return CustomerDebtErrors.NoOpenShiftForCash;
            }
        }

        var now = _clock.GetUtcNow();
        CustomerPayment payment;
        CustomerDebtTransaction transaction;
        try
        {
            (payment, transaction) = CustomerPayment.Collect(
                await NextCodeAsync(now, cancellationToken),
                customer,
                request.Amount,
                request.Method,
                now,
                session.UserId,
                shift?.Id,
                request.Reference,
                request.Note);
        }
        catch (DomainException ex)
        {
            return SaleErrors.From(ex);
        }

        shift?.AddCashMovement(CashMovementType.PayIn, payment.Amount, DrawerReason("Thu nợ", payment, customer), now, session.UserId);
        _payments.Add(payment);
        _journal.Add(transaction);
        _audit.Record(
            AuditActions.CustomerDebtCollected,
            nameof(CustomerPayment),
            payment.Code,
            $"{customer.Name}: thu {Vnd.Format(payment.Amount)} ({SaleLabels.Of(payment.Method)}), công nợ {Vnd.Format(payment.DebtBefore)} → {Vnd.Format(payment.DebtAfter)}");
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return ToDto(payment, customer.Name);
    }

    public async Task<Result<CustomerPaymentDto>> CancelPaymentAsync(int paymentId, string? reason, CancellationToken cancellationToken = default)
    {
        if (AuthorizeCredit() is { } denied)
        {
            return denied;
        }

        var session = _currentUser.Session!;
        var payment = await _payments.GetByIdAsync(paymentId, cancellationToken);
        if (payment is null)
        {
            return CustomerDebtErrors.PaymentNotFound;
        }

        var customer = await _customers.GetByIdAsync(payment.CustomerId, cancellationToken);
        if (customer is null)
        {
            return PartnerErrors.CustomerNotFound(payment.CustomerId);
        }

        var now = _clock.GetUtcNow();
        CustomerDebtTransaction transaction;
        try
        {
            transaction = payment.Cancel(customer, now, session.UserId, reason);
        }
        catch (DomainException ex)
        {
            return SaleErrors.From(ex);
        }

        // Cash collected in a shift that is still open is taken back out of that drawer; a closed shift was already counted.
        var drawerNote = string.Empty;
        if (payment is { Method: PaymentMethod.Cash, ShiftId: { } shiftId } && _shifts is not null
            && await _shifts.GetByIdAsync(shiftId, cancellationToken) is { IsOpen: true } shift)
        {
            shift.AddCashMovement(CashMovementType.PayOut, payment.Amount, DrawerReason("Hủy phiếu thu", payment, customer), now, session.UserId);
            drawerNote = $", chi lại {Vnd.Format(payment.Amount)} từ két ca {shift.Code}";
        }

        _journal.Add(transaction);
        _audit.Record(
            AuditActions.CustomerPaymentCancelled,
            nameof(CustomerPayment),
            payment.Code,
            $"{customer.Name}: hủy phiếu thu {Vnd.Format(payment.Amount)}{drawerNote}, công nợ hiện tại {Vnd.Format(customer.DebtBalance)}. Lý do: {payment.CancelReason}");
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return ToDto(payment, customer.Name);
    }

    public async Task<Result<CustomerCreditDto>> AdjustDebtAsync(
        int customerId,
        decimal change,
        string? reason,
        CancellationToken cancellationToken = default)
    {
        if (AuthorizeCredit() is { } denied)
        {
            return denied;
        }

        var customer = await _customers.GetByIdAsync(customerId, cancellationToken);
        if (customer is null)
        {
            return PartnerErrors.CustomerNotFound(customerId);
        }

        CustomerDebtTransaction transaction;
        try
        {
            transaction = CustomerDebtTransaction.Adjust(customer, change, _clock.GetUtcNow(), _currentUser.Session!.UserId, reason);
        }
        catch (DomainException ex)
        {
            return SaleErrors.From(ex);
        }

        _journal.Add(transaction);
        _audit.Record(
            AuditActions.CustomerDebtAdjusted,
            nameof(Customer),
            customer.Code,
            $"{customer.Name}: {(change > 0 ? "tăng" : "giảm")} công nợ {Vnd.Format(Math.Abs(change))}, " +
            $"{Vnd.Format(transaction.BalanceBefore)} → {Vnd.Format(transaction.BalanceAfter)}. Lý do: {transaction.Note}");
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return CustomerCreditDto.From(customer);
    }

    public async Task<Result<IReadOnlyList<CustomerPaymentDto>>> SearchPaymentsAsync(
        CustomerDebtFilter filter,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (AuthorizeView() is { } denied)
        {
            return denied;
        }

        if (filter.From is { } f && filter.To is { } t && f >= t)
        {
            return CustomerDebtErrors.InvalidPeriod;
        }

        var payments = await _payments.SearchAsync(filter, cancellationToken);
        var names = (await _customers.ListAsync(cancellationToken)).ToDictionary(c => c.Id, c => c.Name);
        IReadOnlyList<CustomerPaymentDto> items = payments
            .OrderByDescending(p => p.PaidAt)
            .ThenByDescending(p => p.Id)
            .Select(p => ToDto(p, names.GetValueOrDefault(p.CustomerId, string.Empty)))
            .ToList();
        return Result.Success(items);
    }

    public async Task<Result<CustomerDebtLedgerDto>> GetLedgerAsync(
        int customerId,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken = default)
    {
        if (AuthorizeView() is { } denied)
        {
            return denied;
        }

        if (from >= to)
        {
            return CustomerDebtErrors.InvalidPeriod;
        }

        var customer = await _customers.GetByIdAsync(customerId, cancellationToken);
        if (customer is null)
        {
            return PartnerErrors.CustomerNotFound(customerId);
        }

        var opening = (await _journal.GetLastBeforeAsync(customerId, from, cancellationToken))?.BalanceAfter ?? 0m;
        var rows = await _journal.ListAsync(customerId, new CustomerDebtFilter(from, to), cancellationToken);
        var entries = rows
            .OrderBy(r => r.OccurredAt)
            .ThenBy(r => r.Id)
            .Select(r => new CustomerDebtEntry(
                r.OccurredAt,
                r.Kind,
                CustomerDebtLabels.Of(r.Kind),
                r.DocumentCode,
                r.Note,
                Math.Max(0, r.Amount),
                Math.Max(0, -r.Amount),
                r.BalanceAfter))
            .ToList();

        return new CustomerDebtLedgerDto(
            customer.Id,
            customer.Name,
            from,
            to,
            opening,
            entries.Sum(e => e.Increase),
            entries.Sum(e => e.Decrease),
            entries.Count == 0 ? opening : entries[^1].Balance,
            entries);
    }

    private static string DrawerReason(string action, CustomerPayment payment, Customer customer)
    {
        var reason = $"{action} {payment.Code} – {customer.Name}";
        return reason.Length <= 200 ? reason : reason[..200];
    }

    private async Task<string> NextCodeAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var prefix = DailyCode.PrefixFor(CodePrefix, now.ToOffset(_options.StoreUtcOffset));
        var last = await _payments.GetLastCodeWithPrefixAsync(prefix, cancellationToken);
        return DailyCode.Next(prefix, last);
    }

    private bool HasAny(params string[] permissions) => permissions.Any(_currentUser.HasPermission);

    private Error? AuthorizeCredit()
    {
        if (_currentUser.Session is null)
        {
            return AuthErrors.NotAuthenticated;
        }

        return _currentUser.HasPermission(Permissions.CustomerCreditManage) ? null : CustomerDebtErrors.CreditForbidden;
    }

    private Error? AuthorizeView()
    {
        if (_currentUser.Session is null)
        {
            return AuthErrors.NotAuthenticated;
        }

        return HasAny(Permissions.CustomerDebtCollect, Permissions.CustomerCreditManage, Permissions.ReportsView)
            ? null
            : CustomerDebtErrors.ViewForbidden;
    }

    private static CustomerPaymentDto ToDto(CustomerPayment payment, string customerName) => new(
        payment.Id,
        payment.Code,
        payment.CustomerId,
        customerName,
        payment.Amount,
        payment.Method,
        SaleLabels.Of(payment.Method),
        payment.PaidAt,
        payment.Reference,
        payment.Note,
        payment.DebtBefore,
        payment.DebtAfter,
        payment.ShiftId,
        payment.IsCancelled,
        payment.CancelledAt,
        payment.CancelReason);
}
