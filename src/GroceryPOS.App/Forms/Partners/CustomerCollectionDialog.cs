using GroceryPOS.Application.Partners;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Partners;
using GroceryPOS.UI.Controls.Buttons;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Inputs;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms.Partners;

/// <summary>
/// Phiếu thu nợ khách hàng: current debt, amount (pre-filled with the whole debt; "Thu hết" / "Thu một nửa"), cash or
/// bank transfer with a reference, note, and a live "khách còn nợ" preview. Passive MVP view of
/// <see cref="CustomerCollectionPresenter"/>; the state lives in its <see cref="CustomerCollectionDraft"/>.
/// </summary>
internal sealed class CustomerCollectionDialog : BaseEditDialog, ICustomerCollectionView
{
    private readonly CustomerCollectionPresenter _presenter;
    private readonly FormNote _debt;
    private readonly ModernCurrencyBox _amount;
    private readonly ModernButton _half;
    private readonly ModernSegmentedControl _method;
    private readonly FormNote _methodHint;
    private readonly ModernTextBox _reference;
    private readonly ModernTextBox _note;
    private readonly FormNote _after;

    public CustomerCollectionDialog(CustomerCollectionPresenter presenter)
        : base(presenter.Title, contentWidth: 412)
    {
        _presenter = presenter;
        SaveText = "Lập phiếu thu";

        AddNote(presenter.HeaderLine, role: FontRole.Subtitle, style: FontStyle.Bold);
        _debt = AddNote(presenter.DebtLine, NoteTone.Muted);
        _amount = AddField("Số tiền thu", new ModernCurrencyBox { Minimum = 0, Maximum = presenter.MaxAmount, Value = presenter.Draft.Amount });
        var chips = AddField(null, new FlowLayoutPanel { Height = 34, WrapContents = false }, fullWidth: true, track: false);
        _half = Chip(presenter.HalfChipText, _presenter.CollectHalf);
        chips.Controls.AddRange([Chip("Thu hết", _presenter.CollectAll), _half]);
        _method = AddField("Hình thức", new ModernSegmentedControl());
        _method.SetItems(CustomerCollectionPresenter.MethodNames, presenter.MethodIndex);
        _methodHint = AddNote(presenter.Draft.MethodHint, NoteTone.Muted);
        _reference = AddField("Chứng từ", new ModernTextBox { PlaceholderText = presenter.Draft.ReferencePlaceholder, MaxLength = 100 });
        _note = AddField("Ghi chú", new ModernTextBox { PlaceholderText = "Ví dụ: trả nợ tiền hàng tháng 11", MaxLength = 500 });
        _after = AddNote(presenter.After.Text, role: FontRole.Subtitle, style: FontStyle.Bold);

        _amount.ValueChanged += (_, _) =>
        {
            _presenter.SetAmount(_amount.ValueOrZero);
            _amount.ClearValidation();
            RenderAfter();
        };
        _method.SelectedIndexChanged += (_, _) =>
        {
            _presenter.SetMethodIndex(Math.Max(0, _method.SelectedIndex));
            _reference.PlaceholderText = _presenter.Draft.ReferencePlaceholder;
            _methodHint.Set(_presenter.Draft.MethodHint, NoteTone.Muted);
        };
        _reference.InnerTextBox.TextChanged += (_, _) => _presenter.SetReference(_reference.Text);
        _note.InnerTextBox.TextChanged += (_, _) => _presenter.SetNote(_note.Text);

        _presenter.Attach(this);
        RenderAfter();
    }

    public CustomerPaymentDto? Payment => _presenter.Payment;

    bool IView.IsAlive => IsAlive;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _amount.SelectAll();
    }

    protected override Task<string?> SaveAsync() => _presenter.SaveAsync();

    private ModernButton Chip(string text, Action apply)
    {
        var button = new ModernButton { Text = text, Variant = ButtonVariant.Secondary, AutoSize = true, Height = 30, Margin = new Padding(0, 0, 6, 0), TabStop = false };
        button.Click += (_, _) =>
        {
            apply();
            _amount.Value = _presenter.Draft.Amount;
            _amount.Focus();
            _amount.SelectAll();
        };
        return button;
    }

    private void RenderAfter()
    {
        var (text, tone) = _presenter.After;
        _after.Set(text, tone.ToNoteTone());
    }

    decimal ICustomerCollectionView.CommitAmount()
    {
        _amount.Commit();
        return _amount.ValueOrZero;
    }

    void ICustomerCollectionView.ShowAmountError(string message)
    {
        _amount.SetError(message);
        _amount.Focus();
    }

    void ICustomerCollectionView.Render()
    {
        _debt.Set(_presenter.DebtLine, NoteTone.Warning);
        _half.Text = _presenter.HalfChipText;
        var amount = _presenter.Draft.Amount;
        _amount.Maximum = Math.Max(_presenter.MaxAmount, 0);
        _amount.Value = Math.Min(amount, _amount.Maximum);
        _amount.ClearValidation();
        RenderAfter();
        _amount.Focus();
        _amount.SelectAll();
    }

    void IView.ShowWarning(string message, string title) => ShowWarning(message, title);

    void IView.ShowInfo(string message, string title) => ShowInfo(message, title);

    bool IView.Confirm(string message, string title, string confirmText, bool danger) =>
        Confirm(message, title, confirmText, "Xem lại", danger: danger);

    void IView.ToastSuccess(string message, string? title) => ToastSuccess(message, title);

    void IView.ToastError(string message, string? title) => ToastError(message, title);
}
