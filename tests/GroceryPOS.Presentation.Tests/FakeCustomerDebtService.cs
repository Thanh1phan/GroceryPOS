using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Partners;

namespace GroceryPOS.Presentation.Tests;

internal sealed class FakeCustomerDebtService : ICustomerDebtService
{
    public Dictionary<int, CustomerCreditDto> Credits { get; } = new();
    public List<CustomerPaymentDto> Payments { get; } = new();
    public List<CustomerDebtFilter> Searches { get; } = new();
    public List<string> Calls { get; } = new();
    public List<CustomerPaymentRequest> Collects { get; } = new();
    public Error? FailReceivablesWith { get; set; }
    public Error? FailSearchWith { get; set; }
    public Error? FailCancelWith { get; set; }
    public Error? FailLimitWith { get; set; }
    public Error? FailAdjustWith { get; set; }

    /// <summary>Awaited inside a payment search when set (to overlap two loads).</summary>
    public Func<Task>? BeforeSearchReturns { get; set; }

    /// <summary>Runs after <see cref="GetCreditAsync"/> returned (simulates a sale on account at the till).</summary>
    public Action? AfterCreditRead { get; set; }

    /// <summary>Answers <see cref="CollectAsync"/>; unset means the test did not expect a collection.</summary>
    public Func<CustomerPaymentRequest, Result<CustomerPaymentDto>>? OnCollect { get; set; }

    public void SetDebt(int customerId, decimal debt) => Credits[customerId] = Credits[customerId] with
    {
        DebtBalance = debt,
        AvailableCredit = Math.Max(0, Credits[customerId].CreditLimit - debt),
    };

    public Task<Result<CustomerCreditDto>> GetCreditAsync(int customerId, CancellationToken cancellationToken = default)
    {
        Calls.Add($"credit:{customerId}");
        var result = Credits.TryGetValue(customerId, out var credit)
            ? Result.Success(credit)
            : Result.Failure<CustomerCreditDto>(PartnerErrors.CustomerNotFound(customerId));
        AfterCreditRead?.Invoke();
        return Task.FromResult(result);
    }

    public Task<Result<CustomerCreditDto>> SetCreditLimitAsync(int customerId, decimal limit, CancellationToken cancellationToken = default)
    {
        Calls.Add($"limit:{customerId}:{limit:0}");
        if (FailLimitWith is { } e)
        {
            return Task.FromResult(Result.Failure<CustomerCreditDto>(e));
        }

        var c = Credits[customerId];
        Credits[customerId] = c with { CreditLimit = limit, AvailableCredit = Math.Max(0, limit - c.DebtBalance) };
        return Task.FromResult(Result.Success(Credits[customerId]));
    }

    public Task<Result<CustomerReceivablesDto>> ListReceivablesAsync(string? search = null, CancellationToken cancellationToken = default)
    {
        Calls.Add("receivables");
        if (FailReceivablesWith is { } e)
        {
            return Task.FromResult(Result.Failure<CustomerReceivablesDto>(e));
        }

        var items = Credits.Values
            .Where(c => c.DebtBalance > 0)
            .OrderByDescending(c => c.DebtBalance)
            .Select(c => new CustomerReceivableDto(c.CustomerId, c.Code, c.Name, c.Phone, c.DebtBalance, c.CreditLimit, null))
            .ToList();
        return Task.FromResult(Result.Success(new CustomerReceivablesDto(items, items.Sum(i => i.DebtBalance), items.Count(i => i.IsOverLimit))));
    }

    public Task<Result<CustomerPaymentDto>> CollectAsync(CustomerPaymentRequest request, CancellationToken cancellationToken = default)
    {
        Collects.Add(request);
        return Task.FromResult(OnCollect?.Invoke(request) ?? throw new InvalidOperationException("Unexpected collection."));
    }

    public Task<Result<CustomerPaymentDto>> CancelPaymentAsync(int paymentId, string? reason, CancellationToken cancellationToken = default)
    {
        Calls.Add($"cancel:{paymentId}:{reason}");
        if (FailCancelWith is { } e)
        {
            return Task.FromResult(Result.Failure<CustomerPaymentDto>(e));
        }

        var payment = Payments.Single(p => p.Id == paymentId) with { IsCancelled = true, CancelReason = reason };
        return Task.FromResult(Result.Success(payment));
    }

    public Task<Result<CustomerCreditDto>> AdjustDebtAsync(int customerId, decimal change, string? reason, CancellationToken cancellationToken = default)
    {
        Calls.Add($"adjust:{customerId}:{change:0}:{reason}");
        if (FailAdjustWith is { } e)
        {
            return Task.FromResult(Result.Failure<CustomerCreditDto>(e));
        }

        SetDebt(customerId, Credits[customerId].DebtBalance + change);
        return Task.FromResult(Result.Success(Credits[customerId]));
    }

    public async Task<Result<IReadOnlyList<CustomerPaymentDto>>> SearchPaymentsAsync(CustomerDebtFilter filter, CancellationToken cancellationToken = default)
    {
        Searches.Add(filter);
        var rows = Payments
            .Where(p => filter.From is null || p.PaidAt >= filter.From)
            .Where(p => filter.To is null || p.PaidAt < filter.To)
            .ToList();
        if (BeforeSearchReturns is { } wait)
        {
            await wait();
        }

        return FailSearchWith is { } e ? Result.Failure<IReadOnlyList<CustomerPaymentDto>>(e) : Result.Success<IReadOnlyList<CustomerPaymentDto>>(rows);
    }

    public Task<Result<CustomerDebtLedgerDto>> GetLedgerAsync(int customerId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The ledger window loads its own data.");
}
