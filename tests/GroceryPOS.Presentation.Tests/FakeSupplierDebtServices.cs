using GroceryPOS.Application.Abstractions;
using GroceryPOS.Application.Common;
using GroceryPOS.Application.Purchasing;

namespace GroceryPOS.Presentation.Tests;

internal sealed class FakeSupplierPaymentService : ISupplierPaymentService
{
    public List<SupplierPayableDto> Payables { get; } = new();
    public List<SupplierPaymentDto> Payments { get; } = new();
    public List<SupplierDocumentFilter> Searches { get; } = new();
    public List<string> Calls { get; } = new();
    public Error? FailPayablesWith { get; set; }
    public Error? FailSearchWith { get; set; }
    public Error? FailCancelWith { get; set; }

    /// <summary>Awaited inside a payment search when set (to overlap two loads).</summary>
    public Func<Task>? BeforeSearchReturns { get; set; }

    /// <summary>Runs after <see cref="ListPayablesAsync"/> returned (simulates another machine changing the debt).</summary>
    public Action? AfterPayablesListed { get; set; }

    public List<SupplierPaymentRequest> Pays { get; } = new();

    /// <summary>Answers <see cref="PayAsync"/>; unset means the test did not expect a payment.</summary>
    public Func<SupplierPaymentRequest, Result<SupplierPaymentDto>>? OnPay { get; set; }

    public Task<Result<SupplierPaymentDto>> PayAsync(SupplierPaymentRequest request, CancellationToken cancellationToken = default)
    {
        Pays.Add(request);
        return Task.FromResult(OnPay?.Invoke(request) ?? throw new InvalidOperationException("Unexpected payment."));
    }

    public Task<Result<SupplierPaymentDto>> CancelAsync(int paymentId, string? reason, CancellationToken cancellationToken = default)
    {
        Calls.Add($"cancel:{paymentId}:{reason}");
        if (FailCancelWith is { } e)
        {
            return Task.FromResult(Result.Failure<SupplierPaymentDto>(e));
        }

        var payment = Payments.Single(p => p.Id == paymentId) with { IsCancelled = true, CancelReason = reason };
        return Task.FromResult(Result.Success(payment));
    }

    public Task<Result<IReadOnlyList<SupplierPayableDto>>> ListPayablesAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("payables");
        var result = FailPayablesWith is { } e
            ? Result.Failure<IReadOnlyList<SupplierPayableDto>>(e)
            : Result.Success<IReadOnlyList<SupplierPayableDto>>(Payables.ToList());
        AfterPayablesListed?.Invoke();
        return Task.FromResult(result);
    }

    public async Task<Result<IReadOnlyList<SupplierPaymentDto>>> SearchAsync(SupplierDocumentFilter filter, CancellationToken cancellationToken = default)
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

        return FailSearchWith is { } e ? Result.Failure<IReadOnlyList<SupplierPaymentDto>>(e) : Result.Success<IReadOnlyList<SupplierPaymentDto>>(rows);
    }

    public Task<Result<SupplierDebtLedgerDto>> GetLedgerAsync(int supplierId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The ledger window loads its own data.");
}

internal sealed class FakeSupplierReturnService : ISupplierReturnService
{
    public List<SupplierReturnSummary> Returns { get; } = new();
    public Dictionary<int, SupplierReturnDto> Details { get; } = new();
    public List<SupplierDocumentFilter> Searches { get; } = new();
    public Error? FailSearchWith { get; set; }

    /// <summary>Receipts by code for <see cref="GetReturnableAsync"/> (the editor re-reads them before posting).</summary>
    public Dictionary<string, ReturnableReceiptDto> Returnable { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<string> ReturnableReads { get; } = new();

    public List<CreateSupplierReturnRequest> Creates { get; } = new();

    /// <summary>Answers <see cref="CreateAsync"/>; unset means the test did not expect a return to be posted.</summary>
    public Func<CreateSupplierReturnRequest, Result<SupplierReturnReceipt>>? OnCreate { get; set; }

    public Task<Result<ReturnableReceiptDto>> GetReturnableAsync(string receiptCode, CancellationToken cancellationToken = default)
    {
        ReturnableReads.Add(receiptCode);
        return Task.FromResult(Returnable.TryGetValue(receiptCode.Trim(), out var dto)
            ? Result.Success(dto)
            : Result.Failure<ReturnableReceiptDto>(PurchasingErrors.ReceiptNotFound));
    }

    public Task<Result<SupplierReturnReceipt>> CreateAsync(CreateSupplierReturnRequest request, CancellationToken cancellationToken = default)
    {
        Creates.Add(request);
        return Task.FromResult(OnCreate?.Invoke(request) ?? throw new InvalidOperationException("Unexpected supplier return."));
    }

    public Task<Result<SupplierReturnDto>> GetAsync(int returnId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Details.TryGetValue(returnId, out var dto)
            ? Result.Success(dto)
            : Result.Failure<SupplierReturnDto>(new Error("supplier_return.not_found", "Không tìm thấy phiếu trả hàng.")));

    public Task<Result<IReadOnlyList<SupplierReturnSummary>>> SearchAsync(SupplierDocumentFilter filter, CancellationToken cancellationToken = default)
    {
        Searches.Add(filter);
        var rows = Returns
            .Where(r => filter.From is null || r.ReturnDate >= filter.From)
            .Where(r => filter.To is null || r.ReturnDate < filter.To)
            .ToList();
        return Task.FromResult(FailSearchWith is { } e
            ? Result.Failure<IReadOnlyList<SupplierReturnSummary>>(e)
            : Result.Success<IReadOnlyList<SupplierReturnSummary>>(rows));
    }
}
