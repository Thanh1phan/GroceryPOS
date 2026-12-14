using GroceryPOS.Application.Common;
using GroceryPOS.Application.Partners;
using GroceryPOS.Presentation.Mvp;
using Microsoft.Extensions.DependencyInjection;

namespace GroceryPOS.Presentation.Partners;

/// <summary>The "Hạn mức &amp; công nợ" dialog as seen by its presenter.</summary>
public interface ICustomerCreditView : IView
{
    /// <summary>Commits half-typed amounts (limit and adjustment) into the presenter.</summary>
    void CommitInputs();

    /// <summary>Marks a field invalid (or clears it with null) – "limit", "amount" or "reason".</summary>
    void ShowFieldError(string field, string? message);

    /// <summary>Redraws the preview line and which adjustment fields are enabled.</summary>
    void Render();
}

/// <summary>
/// Hạn mức &amp; công nợ logic over <see cref="CustomerCreditDraft"/>: sets the credit limit and/or records nợ cũ or a
/// correction with a reason. Saves the limit first, then the adjustment; when the adjustment fails after the limit
/// was saved the dialog says so and stays open for the adjustment alone.
/// </summary>
public sealed class CustomerCreditPresenter : Presenter<ICustomerCreditView>
{
    public const string LimitField = "limit";
    public const string AmountField = "amount";
    public const string ReasonField = "reason";

    public static readonly IReadOnlyList<string> ModeNames = ["Không điều chỉnh", "Ghi thêm nợ", "Giảm nợ"];

    private CustomerCreditDraft? _draft;

    public CustomerCreditPresenter(IServiceScopeFactory scopeFactory)
        : base(scopeFactory)
    {
    }

    public CustomerCreditDraft Draft => _draft ?? throw new InvalidOperationException("Call For(customer) before using the presenter.");

    public string Title => $"Hạn mức & công nợ – {Draft.Customer.Name}";

    public string HeaderLine => $"{Draft.Customer.Code} – {Draft.Customer.Name}";

    /// <summary>The customer's credit position after <see cref="SaveAsync"/> changed anything.</summary>
    public CustomerCreditDto? Saved { get; private set; }

    public CustomerCreditPresenter For(CustomerCreditDto customer)
    {
        ArgumentNullException.ThrowIfNull(customer);
        _draft = new CustomerCreditDraft(customer);
        Saved = null;
        return this;
    }

    public void SetLimit(decimal limit) => Draft.SetLimit(limit);

    public void SetModeIndex(int index)
    {
        Draft.SetMode((DebtAdjustmentMode)Math.Clamp(index, 0, ModeNames.Count - 1));
        if (!Draft.Adjusting)
        {
            View.ShowFieldError(AmountField, null);
            View.ShowFieldError(ReasonField, null);
        }

        View.Render();
    }

    public void SetAdjustAmount(decimal amount) => Draft.SetAdjustAmount(amount);

    public void SetReason(string? reason) => Draft.SetReason(reason);

    /// <summary>Saves; the banner message, empty when a field shows the problem, or null when done.</summary>
    public async Task<string?> SaveAsync()
    {
        View.CommitInputs();
        var draft = Draft;
        View.ShowFieldError(LimitField, draft.LimitBlocker);
        View.ShowFieldError(AmountField, draft.AmountBlocker);
        View.ShowFieldError(ReasonField, draft.ReasonBlocker);
        if (draft.LimitBlocker is not null || draft.AmountBlocker is not null || draft.ReasonBlocker is not null)
        {
            return string.Empty;
        }

        if (!draft.HasChanges)
        {
            return "Chưa có thay đổi nào: đổi hạn mức hoặc chọn \"Ghi thêm nợ\" / \"Giảm nợ\".";
        }

        if (!View.Confirm(draft.ConfirmText, "Hạn mức & công nợ", "Lưu"))
        {
            return string.Empty;
        }

        if (draft.LimitChanged && Saved is null)
        {
            var limit = await UseAsync<ICustomerDebtService, Result<CustomerCreditDto>>(s => s.SetCreditLimitAsync(draft.Customer.CustomerId, draft.Limit));
            if (limit.IsFailure)
            {
                return limit.Error.Message;
            }

            Saved = limit.Value;
        }

        if (draft.Adjusting)
        {
            var adjusted = await UseAsync<ICustomerDebtService, Result<CustomerCreditDto>>(
                s => s.AdjustDebtAsync(draft.Customer.CustomerId, draft.Change, draft.Reason));
            if (adjusted.IsFailure)
            {
                return Saved is null
                    ? adjusted.Error.Message
                    : $"Đã lưu hạn mức nhưng chưa điều chỉnh được công nợ: {adjusted.Error.Message}";
            }

            Saved = adjusted.Value;
        }

        return null;
    }
}
