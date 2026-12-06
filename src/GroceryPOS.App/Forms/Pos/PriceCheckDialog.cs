using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Sales;
using GroceryPOS.UI.Controls.Display;
using GroceryPOS.UI.Controls.Display.Core;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Inputs;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms.Pos;

/// <summary>
/// Kiểm tra giá (F12): scan or type a code to see price, unit, VAT and stock without touching the cart.
/// Stays open for several scans; "Thêm vào giỏ" (Ctrl+Enter) closes it and hands the product to the counter.
/// Passive MVP view of <see cref="PriceCheckPresenter"/>. Laid out by <see cref="BaseEditDialog"/>: a long product
/// name or note wraps and the window grows instead of cutting text off (two lines are kept free so it does not jump
/// between scans).
/// </summary>
internal sealed class PriceCheckDialog : BaseEditDialog, IPriceCheckView
{
    private readonly PriceCheckPresenter _presenter;
    private readonly ModernTextBox _scan;
    private readonly FormNote _name;
    private readonly FormNote _codes;
    private readonly FormNote _price;
    private readonly FormNote _details;
    private readonly FormNote _lineTotal;
    private readonly ModernBadge _stock;
    private readonly FormNote _note;

    public PriceCheckDialog(PriceCheckPresenter presenter)
        : base("Kiểm tra giá", contentWidth: 432)
    {
        _presenter = presenter;
        ConfirmDiscard = false;
        SaveText = "Thêm vào giỏ (Ctrl+Enter)";
        SaveButton.IconGlyph = Glyphs.Cart;
        ShowSaveButton = presenter.AllowAdd;
        CancelText = "Đóng (Esc)";
        AcceptButton = null; // Enter looks up the scanned code

        _scan = AddField(null, new ModernTextBox
        {
            IconGlyph = Glyphs.Barcode,
            PlaceholderText = "Quét mã vạch hoặc nhập mã (3*mã để tính nhiều cái) rồi Enter",
            ReserveMessageSpace = false,
        }, fullWidth: true, track: false);
        _scan.EnterPressed += async (_, _) => await _presenter.CheckAsync(_scan.Text);

        _name = AddNote(null, NoteTone.Normal, FontRole.Title, FontStyle.Bold, minLines: 2);
        _codes = AddNote(null, NoteTone.Muted);
        _price = AddNote(null, NoteTone.Primary, FontRole.Display, FontStyle.Bold);
        _details = AddNote(null, NoteTone.Muted);
        _lineTotal = AddNote(null, NoteTone.Normal, FontRole.Body, FontStyle.Bold);
        _stock = new ModernBadge { Visible = false };
        _stock.Set("Tồn kho", BadgeKind.Neutral); // sizes the row; hidden until a product is shown
        var stockRow = new Panel { Height = _stock.Height, TabStop = false };
        stockRow.Controls.Add(_stock);
        AddField(null, stockRow, fullWidth: true, track: false);
        _note = AddNote(null, NoteTone.Normal, minLines: 2);

        _presenter.Attach(this);
        Render();
    }

    /// <summary>Product and quantity to put in the cart when the dialog closes with OK.</summary>
    public PriceCheckPick? Selected => _presenter.Selected;

    protected override bool CanSave => _presenter.Card.CanAdd;

    bool IView.IsAlive => IsAlive && IsHandleCreated;

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.Enter))
        {
            if (ShowSaveButton)
            {
                SaveButton.PerformClick();
            }

            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override async Task<string?> SaveAsync()
    {
        if (await _presenter.AddAsync())
        {
            return null;
        }

        if (IsAlive)
        {
            _scan.Focus();
        }

        return string.Empty; // the presenter already explained why (note on the card or a message box)
    }

    public void Render()
    {
        var card = _presenter.Card;
        _name.Set(card.Name, card.NameTone.ToNoteTone());
        _codes.Text = card.Codes;
        _price.Text = card.Price;
        _details.Text = card.Details;
        _lineTotal.Text = card.LineTotal ?? string.Empty;
        if (card.Stock is { } stock)
        {
            _stock.Set(stock, card.StockTone.ToBadgeKind());
            _stock.Visible = true;
        }
        else
        {
            _stock.Visible = false;
        }

        _note.Set(card.Note, card.NoteTone.ToNoteTone());
        if (!IsSaving)
        {
            SaveButton.Enabled = card.CanAdd;
        }

        UseWaitCursor = card.IsLooking;
    }

    public void SelectScan() => _scan.SelectAll();

    void IView.ShowWarning(string message, string title) => ShowWarning(message, title);

    void IView.ShowInfo(string message, string title) => ShowInfo(message, title);

    bool IView.Confirm(string message, string title, string confirmText, bool danger) =>
        Confirm(message, title, confirmText, "Hủy", danger: danger);

    void IView.ToastSuccess(string message, string? title) => ToastSuccess(message, title);

    void IView.ToastError(string message, string? title) => ToastError(message, title);
}
