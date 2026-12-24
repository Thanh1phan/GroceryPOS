namespace GroceryPOS.Application.Catalog;

public enum ImportRowOutcome
{
    Created,
    Updated,
    Failed,
}

/// <param name="PackReview">For an updated row whose selling price changed while the product has packs (lốc, thùng…):
/// the reminder to review the pack prices; <see cref="NeedsPackReview"/> when a pack now looks wrong.</param>
public sealed record ImportRowResult(int RowNumber, string Code, ImportRowOutcome Outcome, string? Message, PackPriceReview? PackReview = null)
{
    public bool NeedsPackReview => PackReview is { NeedsAttention: true };
}

public sealed record ImportSummary(int Created, int Updated, int Failed, IReadOnlyList<ImportRowResult> Rows)
{
    /// <summary>Updated products whose pack prices (lốc, thùng…) should be reviewed after the new selling price.</summary>
    public int PackReviews => Rows.Count(r => r.NeedsPackReview);
}
