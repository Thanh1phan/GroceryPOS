using GroceryPOS.Application.Abstractions;
using GroceryPOS.Domain.Partners;
using Microsoft.EntityFrameworkCore;

namespace GroceryPOS.Infrastructure.Persistence.Repositories;

internal sealed class CustomerPaymentRepository : EfRepository<CustomerPayment>, ICustomerPaymentRepository
{
    public CustomerPaymentRepository(GroceryDbContext context) : base(context)
    {
    }

    public Task<string?> GetLastCodeWithPrefixAsync(string prefix, CancellationToken cancellationToken = default) =>
        LastCodeAsync(Set.Select(p => p.Code), prefix, cancellationToken);

    public async Task<IReadOnlyList<CustomerPayment>> SearchAsync(CustomerDebtFilter filter, CancellationToken cancellationToken = default)
    {
        IQueryable<CustomerPayment> query = Set;
        if (filter.From is { } from)
        {
            query = query.Where(p => p.PaidAt >= from);
        }

        if (filter.To is { } to)
        {
            query = query.Where(p => p.PaidAt < to);
        }

        if (filter.CustomerId is { } customerId)
        {
            query = query.Where(p => p.CustomerId == customerId);
        }

        return await query.OrderByDescending(p => p.PaidAt).ThenByDescending(p => p.Id).ToListAsync(cancellationToken);
    }
}

internal sealed class CustomerDebtTransactionRepository : ICustomerDebtTransactionRepository
{
    private readonly GroceryDbContext _context;

    public CustomerDebtTransactionRepository(GroceryDbContext context)
    {
        _context = context;
    }

    private DbSet<CustomerDebtTransaction> Set => _context.Set<CustomerDebtTransaction>();

    public void Add(CustomerDebtTransaction transaction) => Set.Add(transaction);

    public async Task<IReadOnlyList<CustomerDebtTransaction>> ListAsync(
        int customerId,
        CustomerDebtFilter filter,
        CancellationToken cancellationToken = default)
    {
        var query = Set.Where(t => t.CustomerId == customerId);
        if (filter.From is { } from)
        {
            query = query.Where(t => t.OccurredAt >= from);
        }

        if (filter.To is { } to)
        {
            query = query.Where(t => t.OccurredAt < to);
        }

        return await query.OrderBy(t => t.OccurredAt).ThenBy(t => t.Id).ToListAsync(cancellationToken);
    }

    public Task<CustomerDebtTransaction?> GetLastBeforeAsync(int customerId, DateTimeOffset before, CancellationToken cancellationToken = default) =>
        Set.Where(t => t.CustomerId == customerId && t.OccurredAt < before)
            .OrderByDescending(t => t.OccurredAt)
            .ThenByDescending(t => t.Id)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<int, DateTimeOffset>> GetLastActivityAsync(
        IReadOnlyCollection<int> customerIds,
        CancellationToken cancellationToken = default)
    {
        if (customerIds.Count == 0)
        {
            return new Dictionary<int, DateTimeOffset>();
        }

        // Aggregated in memory: SQLite stores DateTimeOffset through a value converter, which MAX cannot see through.
        var rows = await Set.Where(t => customerIds.Contains(t.CustomerId))
            .Select(t => new { t.CustomerId, t.OccurredAt })
            .ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.CustomerId).ToDictionary(g => g.Key, g => g.Max(r => r.OccurredAt));
    }
}
