using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Sales;
using GroceryPOS.UI.Controls.Buttons;
using GroceryPOS.UI.Controls.Display;
using GroceryPOS.UI.Controls.Feedback;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Inputs;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms.Pos;

/// <summary>
/// Kiểm tra giá (F12): scan or type a code to see price, unit, VAT and stock without touching the cart.
/// Stays open for several scans; "Thêm vào giỏ" (Ctrl+Enter) closes it and hands the product to the counter.
/// Passive MVP view of <see cref="PriceCheckPresenter"/>.
/// </summary>
internal sealed class PriceCheckDialog : Form, IPriceCheckView
{
    private readonly PriceCheckPresenter _presenter;
    private readonly ModernTextBox _scan;
    private readonly ToneLabel _name;
    private readonly ToneLabel _codes;
    private readonly ToneLabel _price;
    private readonly ToneLabel _details;
    private readonly ToneLabel _lineTotal;
    private readonly ModernBadge _stock;
    private readonly ToneLabel _note;
    private readonly ModernButton _add;

    public PriceCheckDialog(PriceCheckPresenter presenter)
    {
        _presenter = presenter;
        Text = "Kiểm tra giá";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(480, 432);

        _scan = new ModernTextBox
        {
            Location = new Point(24, 20),
            Width = 432,
            IconGlyph = Glyphs.Barcode,
            PlaceholderText = "Quét mã vạch hoặc nhập mã (3*mã để tính nhiều cái) rồi Enter",
            ReserveMessageSpace = false,
        };
        _scan.EnterPressed += async (_, _) => await _presenter.CheckAsync(_scan.Text);

        _name = new ToneLabel { Location = new Point(24, 80), Size = new Size(432, 56), Font = ThemeFonts.Get(FontRole.Title, FontStyle.Bold) };
        _codes = new ToneLabel { Location = new Point(24, 138), Size = new Size(432, 22), Tone = LabelTone.Muted };
        _price = new ToneLabel { Location = new Point(24, 164), Size = new Size(432, 64), Font = ThemeFonts.Get(FontRole.Display, FontStyle.Bold), Tone = LabelTone.Primary, TextAlign = ContentAlignment.MiddleLeft };
        _details = new ToneLabel { Location = new Point(24, 232), Size = new Size(432, 24), Tone = LabelTone.Muted };
        _lineTotal = new ToneLabel { Location = new Point(24, 258), Size = new Size(432, 24), Font = ThemeFonts.Get(FontRole.Body, FontStyle.Bold) };
        _stock = new ModernBadge { Location = new Point(24, 288), Visible = false };
        _note = new ToneLabel { Location = new Point(24, 318), Size = new Size(432, 44) };

        _add = new ModernButton
        {
            Text = "Thêm vào giỏ (Ctrl+Enter)",
            Variant = ButtonVariant.Primary,
            IconGlyph = Glyphs.Cart,
            Location = new Point(24, 372),
            Size = new Size(250, 40),
            Enabled = false,
            Visible = presenter.AllowAdd,
        };
        _add.Click += async (_, _) => await AddAsync();
        var close = new ModernButton { Text = "Đóng (Esc)", Variant = ButtonVariant.Secondary, Location = new Point(306, 372), Size = new Size(150, 40), DialogResult = DialogResult.Cancel };

        CancelButton = close;
        Controls.AddRange([_scan, _name, _codes, _price, _details, _lineTotal, _stock, _note, _add, close]);
        Load += (_, _) =>
        {
            ThemeManager.Track(this);
            _scan.Focus();
        };

        _presenter.Attach(this);
        Render();
    }

    /// <summary>Product and quantity to put in the cart when the dialog closes with OK.</summary>
    public PriceCheckPick? Selected => _presenter.Selected;

    public bool IsAlive => !IsDisposed && !Disposing && IsHandleCreated;

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.Enter))
        {
            _ = AddAsync();
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    private async Task AddAsync()
    {
        if (await _presenter.AddAsync() && IsAlive)
        {
            DialogResult = DialogResult.OK;
        }
        else if (IsAlive)
        {
            _scan.Focus();
        }
    }

    public void Render()
    {
        var card = _presenter.Card;
        _name.Text = card.Name;
        _name.Tone = card.NameTone.ToLabelTone();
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

        _note.Text = card.Note ?? string.Empty;
        _note.Tone = card.NoteTone.ToLabelTone();
        _add.Enabled = card.CanAdd;
        UseWaitCursor = card.IsLooking;
    }

    public void SelectScan() => _scan.SelectAll();

    public void ShowWarning(string message, string title) => ModernDialog.Warning(this, message, title);

    public void ShowInfo(string message, string title) => ModernDialog.Info(this, message, title);

    public bool Confirm(string message, string title, string confirmText, bool danger = false) =>
        ModernDialog.Confirm(this, message, title, confirmText, "Hủy", danger: danger);

    public void ToastSuccess(string message, string? title = null) => Toaster.Success(this, message, title);

    public void ToastError(string message, string? title = null) => Toaster.Error(this, message, title);
}
