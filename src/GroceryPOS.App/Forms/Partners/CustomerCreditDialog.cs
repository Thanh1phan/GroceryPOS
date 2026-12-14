using GroceryPOS.Application.Partners;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Partners;
using GroceryPOS.UI.Controls.Buttons;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Inputs;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms.Partners;

/// <summary>
/// Hạn mức &amp; công nợ of one customer: the credit limit (0 = không cho mua ghi nợ) and an optional adjustment –
/// "Ghi thêm nợ" (nợ cũ from the notebook) or "Giảm nợ" (a correction) – with a required reason and one-click
/// suggestions, plus a live preview of the debt and available credit. Passive MVP view of
/// <see cref="CustomerCreditPresenter"/>.
/// </summary>
internal sealed class CustomerCreditDialog : BaseEditDialog, ICustomerCreditView
{
    private readonly CustomerCreditPresenter _presenter;
    private readonly ModernCurrencyBox _limit;
    private readonly ModernSegmentedControl _mode;
    private readonly ModernCurrencyBox _amount;
    private readonly ModernTextBox _reason;
    private readonly FlowLayoutPanel _suggestions;
    private readonly FormNote _preview;

    public CustomerCreditDialog(CustomerCreditPresenter presenter)
        : base(presenter.Title, contentWidth: 440)
    {
        _presenter = presenter;
        SaveText = "Lưu";
        var draft = presenter.Draft;

        AddNote(presenter.HeaderLine, role: FontRole.Subtitle, style: FontStyle.Bold);
        AddNote(draft.CurrentLine, NoteTone.Muted);
        _limit = AddField("Hạn mức ghi nợ (0 = không cho nợ)", new ModernCurrencyBox { Minimum = 0, Maximum = 10_000_000_000m, Value = draft.Limit });
        _mode = AddField("Điều chỉnh công nợ", new ModernSegmentedControl());
        _mode.SetItems(CustomerCreditPresenter.ModeNames, 0);
        _amount = AddField("Số tiền điều chỉnh", new ModernCurrencyBox { Minimum = 0, Maximum = 10_000_000_000m, Value = 0 });
        _reason = AddField("Lý do", new ModernTextBox { PlaceholderText = "Bắt buộc khi điều chỉnh công nợ", MaxLength = 500 });
        _suggestions = AddField(null, new FlowLayoutPanel { Height = 34, WrapContents = false }, fullWidth: true, track: false);
        AddNote("Tiền khách trả nợ hãy lập phiếu thu (Thu nợ) để tiền mặt vào két của ca.", NoteTone.Muted);
        _preview = AddNote(string.Empty, role: FontRole.Subtitle, style: FontStyle.Bold, minLines: 2);

        _limit.ValueChanged += (_, _) =>
        {
            _presenter.SetLimit(_limit.ValueOrZero);
            _limit.ClearValidation();
            RenderPreview();
        };
        _mode.SelectedIndexChanged += (_, _) => _presenter.SetModeIndex(Math.Max(0, _mode.SelectedIndex));
        _amount.ValueChanged += (_, _) =>
        {
            _presenter.SetAdjustAmount(_amount.ValueOrZero);
            _amount.ClearValidation();
            RenderPreview();
        };
        _reason.InnerTextBox.TextChanged += (_, _) =>
        {
            _presenter.SetReason(_reason.Text);
            _reason.ClearValidation();
            RenderPreview();
        };

        _presenter.Attach(this);
        ((ICustomerCreditView)this).Render();
    }

    public CustomerCreditDto? Saved => _presenter.Saved;

    bool IView.IsAlive => IsAlive;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _limit.Focus();
        _limit.SelectAll();
    }

    protected override Task<string?> SaveAsync() => _presenter.SaveAsync();

    private void RenderPreview()
    {
        var (text, warning) = _presenter.Draft.Preview;
        _preview.Set(text, warning ? NoteTone.Warning : NoteTone.Normal);
    }

    private void RenderSuggestions()
    {
        _suggestions.SuspendLayout();
        foreach (Control old in _suggestions.Controls.Cast<Control>().ToList())
        {
            old.Dispose();
        }

        foreach (var suggestion in _presenter.Draft.ReasonSuggestions)
        {
            var chip = new ModernButton { Text = suggestion, Variant = ButtonVariant.Secondary, AutoSize = true, Height = 30, Margin = new Padding(0, 0, 6, 0), TabStop = false };
            chip.Click += (_, _) =>
            {
                _reason.Text = suggestion;
                _reason.Focus();
            };
            _suggestions.Controls.Add(chip);
        }

        _suggestions.ResumeLayout();
        ThemeManager.Apply(_suggestions);
    }

    void ICustomerCreditView.CommitInputs()
    {
        _limit.Commit();
        _amount.Commit();
        _presenter.SetLimit(_limit.ValueOrZero);
        _presenter.SetAdjustAmount(_amount.ValueOrZero);
        _presenter.SetReason(_reason.Text);
    }

    void ICustomerCreditView.ShowFieldError(string field, string? message)
    {
        Control target = field switch
        {
            CustomerCreditPresenter.LimitField => _limit,
            CustomerCreditPresenter.AmountField => _amount,
            _ => _reason,
        };
        var box = (ModernTextBox)target;
        if (message is null)
        {
            box.ClearValidation();
        }
        else
        {
            box.SetError(message);
        }
    }

    void ICustomerCreditView.Render()
    {
        var adjusting = _presenter.Draft.Adjusting;
        _amount.Enabled = adjusting;
        _reason.Enabled = adjusting;
        _suggestions.Enabled = adjusting;
        RenderSuggestions();
        RenderPreview();
        if (adjusting && IsHandleCreated)
        {
            _amount.Focus();
            _amount.SelectAll();
        }
    }

    void IView.ShowWarning(string message, string title) => ShowWarning(message, title);

    void IView.ShowInfo(string message, string title) => ShowInfo(message, title);

    bool IView.Confirm(string message, string title, string confirmText, bool danger) =>
        Confirm(message, title, confirmText, "Xem lại", danger: danger);

    void IView.ToastSuccess(string message, string? title) => ToastSuccess(message, title);

    void IView.ToastError(string message, string? title) => ToastError(message, title);
}
