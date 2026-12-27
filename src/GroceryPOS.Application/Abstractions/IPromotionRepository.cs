using GroceryPOS.Domain.Promotions;

namespace GroceryPOS.Application.Abstractions;

public interface IPromotionRepository : IRepository<Promotion>
{
    /// <summary>Every promotion code (KM0001…), to number the next one.</summary>
    Task<IReadOnlyList<string>> ListCodesAsync(CancellationToken cancellationToken = default);

    /// <summary>Promotions not stopped whose dates include <paramref name="date"/> (store calendar), with their items.</summary>
    Task<IReadOnlyList<Promotion>> ListOnDateAsync(DateOnly date, CancellationToken cancellationToken = default);
}
