using GroceryPOS.Application.Common;
using GroceryPOS.Application.Promotions;
using GroceryPOS.Domain.Promotions;

namespace GroceryPOS.Presentation.Tests;

internal sealed class FakePromotionService : IPromotionService
{
    public List<PromotionDto> Items { get; } = new();
    public Dictionary<int, PromotionDetailDto> Details { get; } = new();
    public Error? FailWith { get; set; }
    public Error? GetFailsWith { get; set; }
    public Error? SaveFailsWith { get; set; }
    public Error? StopFailsWith { get; set; }
    public List<string> Calls { get; } = new();
    public SavePromotionRequest? LastRequest { get; private set; }

    public Task<Result<IReadOnlyList<PromotionDto>>> ListAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("list");
        return Task.FromResult(FailWith is { } e
            ? Result.Failure<IReadOnlyList<PromotionDto>>(e)
            : Result.Success<IReadOnlyList<PromotionDto>>(Items.ToList()));
    }

    public Task<Result<PromotionDetailDto>> GetAsync(int promotionId, CancellationToken cancellationToken = default)
    {
        Calls.Add($"get:{promotionId}");
        return Task.FromResult(GetFailsWith is { } e ? Result.Failure<PromotionDetailDto>(e) : Result.Success(Details[promotionId]));
    }

    public Task<Result<PromotionDto>> CreateAsync(SavePromotionRequest request, CancellationToken cancellationToken = default)
    {
        Calls.Add($"create:{request.Name}");
        LastRequest = request;
        return Task.FromResult(SaveFailsWith is { } e ? Result.Failure<PromotionDto>(e) : Result.Success(ToDto(99, request)));
    }

    public Task<Result<PromotionDto>> UpdateAsync(int promotionId, SavePromotionRequest request, CancellationToken cancellationToken = default)
    {
        Calls.Add($"update:{promotionId}:{request.Name}");
        LastRequest = request;
        return Task.FromResult(SaveFailsWith is { } e ? Result.Failure<PromotionDto>(e) : Result.Success(ToDto(promotionId, request)));
    }

    public Task<Result<PromotionDto>> StopAsync(int promotionId, CancellationToken cancellationToken = default)
    {
        Calls.Add($"stop:{promotionId}");
        var dto = Items.FirstOrDefault(p => p.Id == promotionId);
        return Task.FromResult(StopFailsWith is { } e || dto is null
            ? Result.Failure<PromotionDto>(StopFailsWith ?? Error.NotFound("x"))
            : Result.Success(dto with { Status = PromotionStatus.Stopped }));
    }

    /// <summary>What the till gets as today's promotions.</summary>
    public List<PromotionRule> Today { get; } = new();

    public Error? TodayFailsWith { get; set; }

    public Task<Result<IReadOnlyList<PromotionRule>>> ListForTodayAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("today");
        return Task.FromResult(TodayFailsWith is { } e
            ? Result.Failure<IReadOnlyList<PromotionRule>>(e)
            : Result.Success<IReadOnlyList<PromotionRule>>(Today.ToList()));
    }

    private static PromotionDto ToDto(int id, SavePromotionRequest r) =>
        new(id, $"KM{id:0000}", r.Name, r.Type, r.StartDate, r.EndDate, r.Days, r.StartTime, r.EndTime,
            PromotionStatus.Running, r.Items.Count, string.Empty, null, null);
}
