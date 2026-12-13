using GroceryPOS.Domain.Partners;

namespace GroceryPOS.Application.Abstractions;

/// <summary>Period/customer filter for customer debt documents; [From, To) in UTC, either end open.</summary>
public sealed record CustomerDebtFilter(DateTimeOffset? From = null, DateTimeOffset? To = null, int? CustomerId = null);

public interface ICustomerPaymentRepository : IRepository<CustomerPayment>
{
    /// <summary>Highest slip code starting with <paramref name="prefix"/>, or null if none exists yet.</summary>
    Task<string?> GetLastCodeWithPrefixAsync(string prefix, CancellationToken cancellationToken = default);

    /// <summary>Slips (cancelled ones included) whose <see cref="CustomerPayment.PaidAt"/> lies in [From, To), newest first.</summary>
    Task<IReadOnlyList<CustomerPayment>> SearchAsync(CustomerDebtFilter filter, CancellationToken cancellationToken = default);
}

/// <summary>The customer debt journal; rows are only ever added.</summary>
public interface ICustomerDebtTransactionRepository
{
    void Add(CustomerDebtTransaction transaction);

    /// <summary>Journal rows of one customer in [From, To) (CustomerId of the filter is ignored), oldest first.</summary>
    Task<IReadOnlyList<CustomerDebtTransaction>> ListAsync(int customerId, CustomerDebtFilter filter, CancellationToken cancellationToken = default);

    /// <summary>The customer's last journal row before <paramref name="before"/> (its balance is the opening balance), or null.</summary>
    Task<CustomerDebtTransaction?> GetLastBeforeAsync(int customerId, DateTimeOffset before, CancellationToken cancellationToken = default);

    /// <summary>Time of each listed customer's latest journal row (for "lần cuối phát sinh" in the receivables list).</summary>
    Task<IReadOnlyDictionary<int, DateTimeOffset>> GetLastActivityAsync(IReadOnlyCollection<int> customerIds, CancellationToken cancellationToken = default);
}
