using GroceryPOS.Application.Inventory;
using GroceryPOS.Application.Purchasing;
using GroceryPOS.Domain.Inventory;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Purchasing;
using GroceryPOS.UI.Controls.Buttons;
using GroceryPOS.UI.Controls.Feedback;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Grids;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Inputs;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms.Purchasing;

/// <summary>
/// Phiếu nhập hàng editor: supplier, supplier invoice number and note; scan (<c>24*mã</c>), F3 search or F4 reorder
/// suggestions to add lines at the last cost; per-line quantity, supplier price, line discount and optional new shelf
/// price with a live preview of landed cost, new average cost and margin; receipt discount, amount paid ("Trả đủ")
/// and the resulting debt. Ctrl+S saves the draft, F9 saves and posts it, then shows the completion summary.
/// Passive MVP view of <see cref="GoodsReceiptEditorPresenter"/>; the state lives in its <see cref="GoodsReceiptDraft"/>.
/// </summary>
internal sealed class GoodsReceiptEditorForm : BaseForm, IGoodsReceiptEditorView
{
    private readonly GoodsReceiptEditorPresenter _presenter;

    private readonly Label _heading;
    private readonly ModernComboBox _supplier;
    private readonly Label _supplierInfo;
    private readonly ModernTextBox _invoiceNo;
    private readonly ModernTextBox _note;
    private readonly ModernTextBox _scan;
    private readonly Label _message;
    private readonly ModernDataGrid _grid;

    private readonly Label _lineTitle;
    private readonly Label _lineInfo;
    private readonly ModernNumericBox _qty;
    private readonly ModernCurrencyBox _cost;
    private readonly ModernCurrencyBox _lineDiscount;
    private readonly ModernCurrencyBox _newPrice;
    private readonly ModernTextBox _lot;
    private readonly ModernTextBox _expiry;
    private readonly Label _linePreview;
    private readonly ModernButton _applyLine;
    private readonly ModernButton _removeLine;
    private readonly ModernButton _changeUnit;
    private readonly Label _costCaption;
    private readonly Label _newPriceCaption;

    private readonly Label _amounts;
    private readonly ModernCurrencyBox _discount;
    private readonly Label _total;
    private readonly ModernCurrencyBox _paid;
    private readonly CheckBox _payInFull;
    private readonly Label _debt;
    private readonly Label _status;
    private readonly ModernButton _save;
    private readonly ModernButton _complete;
    private bool _rendering;

    public GoodsReceiptEditorForm(GoodsReceiptEditorPresenter presenter)
    {
        _presenter = presenter;
        var draft = presenter.Draft;

        Text = GoodsReceiptEditorPresenter.Title;
        MinimizeBox = false;
        ClientSize = new Size(1320, 780);
        MinimumSize = new Size(1100, 640);
        Padding = new Padding(20);

        // ---- Header: supplier + references --------------------------------------------------------------
        _heading = new Label { Dock = DockStyle.Top, Height = 34, Font = new Font(Font.FontFamily, 13, FontStyle.Bold) };
        _supplier = new ModernComboBox
        {
            Width = 320,
            DropDownStyle = ComboBoxStyle.DropDown,
            FilterAsYouType = true,
            LimitToList = true,
            PlaceholderText = "Chọn nhà cung cấp…",
            IconGlyph = Glyphs.People,
            ReserveMessageSpace = false,
            DisplayMember = nameof(GoodsReceiptSupplierOption.Display),
            ValueMember = nameof(GoodsReceiptSupplierOption.Id),
            DataSource = presenter.SupplierOptions.ToList(),
        };
        _supplier.SelectedIndexChanged += (_, _) =>
        {
            if (!_rendering)
            {
                _ = _presenter.SetSupplierAsync(_supplier.SelectedValue as int?);
                _supplierInfo!.Text = _presenter.SupplierInfo;
            }
        };
        _invoiceNo = new ModernTextBox { Width = 170, PlaceholderText = "Số HĐ của NCC", MaxLength = 50, ReserveMessageSpace = false, Margin = new Padding(12, 0, 0, 0) };
        _note = new ModernTextBox { Width = 420, PlaceholderText = "Ghi chú (giao hàng, người nhận…)", MaxLength = 500, ReserveMessageSpace = false, Margin = new Padding(12, 0, 0, 0) };
        _invoiceNo.InnerTextBox.TextChanged += (_, _) => UpdateReference();
        _note.InnerTextBox.TextChanged += (_, _) => UpdateReference();
        var headerRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, WrapContents = false };
        headerRow.Controls.AddRange([_supplier, _invoiceNo, _note]);
        _supplierInfo = new Label { Dock = DockStyle.Top, Height = 22, ForeColor = SystemColors.GrayText };

        // ---- Scan row -----------------------------------------------------------------------------------
        _scan = new ModernTextBox { Width = 380, IconGlyph = Glyphs.Barcode, PlaceholderText = "Quét mã vạch / nhập mã SP (24*mã = 24 cái)  F2", ReserveMessageSpace = false };
        _scan.EnterPressed += (_, _) => _presenter.Scan(_scan.Text);
        var search = SmallButton("Tìm SP (F3)", Glyphs.Search, ButtonVariant.Secondary, () => _presenter.PickProduct(_scan.Text));
        var suggest = SmallButton("Thêm hàng sắp hết (F4)", Glyphs.Warning, ButtonVariant.Secondary, () => _ = _presenter.AddSuggestionsAsync());
        var scanRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 52, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };
        scanRow.Controls.AddRange([_scan, search, suggest]);
        _message = new Label { Dock = DockStyle.Top, Height = 24, ForeColor = SystemColors.GrayText, Text = presenter.HintText };

        // ---- Lines grid ---------------------------------------------------------------------------------
        _grid = new ModernDataGrid { Dock = DockStyle.Fill, EmptyText = "Quét mã, nhấn F3 để tìm hoặc F4 để thêm các SP sắp hết hàng.", PageSize = 200, ShowPager = false };
        _grid.AddTextColumn(nameof(GoodsReceiptDraftLine.ProductCode), "Mã SP", width: 90);
        _grid.AddTextColumn(nameof(GoodsReceiptDraftLine.ProductName), "Tên sản phẩm");
        _grid.AddTextColumn(nameof(GoodsReceiptDraftLine.UnitDisplay), "ĐVT nhập", width: 105);
        _grid.AddNumberColumn(nameof(GoodsReceiptDraftLine.StockBefore), "Tồn", width: 70, decimals: 3);
        _grid.AddNumberColumn(nameof(GoodsReceiptDraftLine.Quantity), "SL nhập", width: 80, decimals: 3);
        _grid.AddMoneyColumn(nameof(GoodsReceiptDraftLine.UnitCost), "Giá nhập", width: 105);
        _grid.AddMoneyColumn(nameof(GoodsReceiptDraftLine.LastPurchaseCost), "Lần trước", width: 100);
        _grid.AddMoneyColumn(nameof(GoodsReceiptDraftLine.DiscountAmount), "CK", width: 90);
        _grid.AddMoneyColumn(nameof(GoodsReceiptDraftLine.NetAmount), "Thành tiền", width: 120);
        _grid.AddMoneyColumn(nameof(GoodsReceiptDraftLine.EffectiveUnitCost), "Giá thực", width: 100);
        _grid.AddMoneyColumn(nameof(GoodsReceiptDraftLine.NewAverageCost), "Giá vốn mới", width: 105);
        _grid.AddMoneyColumn(nameof(GoodsReceiptDraftLine.SellPriceAfter), "Giá bán", width: 100);
        _grid.AddTextColumn(nameof(GoodsReceiptDraftLine.LotDisplay), "Lô / HSD", width: 140);
        _grid.AddNumberColumn(nameof(GoodsReceiptDraftLine.MarginPercent), "Lãi %", width: 65, decimals: 1);
        _grid.AddTextColumn(nameof(GoodsReceiptDraftLine.StatusName), "Lưu ý", width: 110);
        _grid.SelectionChanged += (_, _) => RenderSelected();
        _grid.RowActivated += (_, _) => ((IGoodsReceiptEditorView)this).FocusLineEditor();
        _grid.InnerGrid.CellFormatting += OnCellFormatting;
        _grid.InnerGrid.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete)
            {
                _presenter.RemoveSelected();
                e.Handled = true;
            }
        };

        // ---- Right: line editor -------------------------------------------------------------------------
        _lineTitle = new Label { Dock = DockStyle.Top, Height = 44, Font = new Font(Font.FontFamily, 10, FontStyle.Bold), Text = GoodsReceiptEditorPresenter.LineTitle(null) };
        _lineInfo = new Label { Dock = DockStyle.Top, Height = 80, ForeColor = SystemColors.GrayText };
        _qty = new ModernNumericBox { Dock = DockStyle.Top, DecimalPlaces = 3, Minimum = 0, Maximum = 1_000_000, Enabled = false };
        _cost = new ModernCurrencyBox { Dock = DockStyle.Top, Minimum = 0, Maximum = 1_000_000_000, Enabled = false };
        _lineDiscount = new ModernCurrencyBox { Dock = DockStyle.Top, Minimum = 0, Maximum = 10_000_000_000, Enabled = false };
        _newPrice = new ModernCurrencyBox { Dock = DockStyle.Top, Minimum = 0, Maximum = 1_000_000_000, AllowEmpty = true, Enabled = false };
        foreach (var box in LineBoxes)
        {
            box.EnterPressed += (_, _) => _presenter.ApplyLine(backToScan: box == _newPrice || (box == _lineDiscount && !draft.CanChangePrices));
        }

        _lot = new ModernTextBox { Dock = DockStyle.Fill, PlaceholderText = "Số lô", MaxLength = StockLot.LotNumberLength, Enabled = false, Margin = new Padding(0, 0, 6, 0) };
        _expiry = new ModernTextBox { Dock = DockStyle.Fill, PlaceholderText = "dd/MM/yyyy", MaxLength = 10, Enabled = false, Margin = new Padding(0) };
        _lot.EnterPressed += (_, _) => _expiry.Focus();
        _expiry.EnterPressed += (_, _) => _presenter.ApplyLine(backToScan: true);
        var lotRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 2 };
        lotRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        lotRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        lotRow.Controls.Add(new Label { Text = "Số lô", AutoSize = true, Padding = new Padding(0, 6, 0, 0) }, 0, 0);
        lotRow.Controls.Add(new Label { Text = "Hạn sử dụng (Ctrl+H)", AutoSize = true, Padding = new Padding(0, 6, 0, 0) }, 1, 0);
        lotRow.Controls.Add(_lot, 0, 1);
        lotRow.Controls.Add(_expiry, 1, 1);

        _linePreview = new Label { Dock = DockStyle.Top, Height = 76, Padding = new Padding(0, 6, 0, 0) };
        _applyLine = new ModernButton { Text = "Ghi dòng (Enter)", Variant = ButtonVariant.Primary, IconGlyph = Glyphs.Accept, Width = 280, Height = 38, Margin = new Padding(0, 0, 0, 6), Enabled = false };
        _applyLine.Click += (_, _) => _presenter.ApplyLine(backToScan: true);
        _removeLine = new ModernButton { Text = "Bỏ dòng (Del)", Variant = ButtonVariant.Ghost, IconGlyph = Glyphs.Delete, Width = 280, Height = 38, Enabled = false };
        _removeLine.Click += (_, _) => _presenter.RemoveSelected();
        _changeUnit = new ModernButton { Text = "Đổi đơn vị (Ctrl+U)", Variant = ButtonVariant.Secondary, IconGlyph = Glyphs.Refresh, Width = 280, Height = 38, Margin = new Padding(0, 0, 0, 6), Enabled = false };
        _changeUnit.Click += (_, _) => _presenter.ChangeUnit();
        var lineButtons = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 140, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        lineButtons.Controls.AddRange([_applyLine, _changeUnit, _removeLine]);

        var side = new Panel { Dock = DockStyle.Right, Width = 300, Padding = new Padding(16, 0, 0, 0), AutoScroll = true };
        side.Controls.Add(lineButtons);
        side.Controls.Add(_linePreview);
        side.Controls.Add(lotRow);
        side.Controls.Add(_newPrice);
        _newPriceCaption = Caption(presenter.NewPriceCaption);
        side.Controls.Add(_newPriceCaption);
        side.Controls.Add(_lineDiscount);
        side.Controls.Add(Caption("Chiết khấu dòng (₫)"));
        side.Controls.Add(_cost);
        _costCaption = Caption(GoodsReceiptEditorPresenter.CostCaption(null));
        side.Controls.Add(_costCaption);
        side.Controls.Add(_qty);
        side.Controls.Add(Caption("Số lượng nhập"));
        side.Controls.Add(_lineInfo);
        side.Controls.Add(_lineTitle);

        // ---- Bottom: totals + actions -------------------------------------------------------------------
        _amounts = new Label { AutoSize = true, Margin = new Padding(0, 12, 16, 0) };
        _discount = new ModernCurrencyBox { Width = 150, Minimum = 0, Maximum = 10_000_000_000, ReserveMessageSpace = false };
        _discount.ValueChanged += (_, _) =>
        {
            if (!_rendering)
            {
                _presenter.SetDiscount(_discount.ValueOrZero);
            }
        };
        _total = new Label { AutoSize = true, Margin = new Padding(16, 8, 16, 0), Font = new Font(Font.FontFamily, 13, FontStyle.Bold) };
        _paid = new ModernCurrencyBox { Width = 150, Minimum = 0, Maximum = 10_000_000_000, ReserveMessageSpace = false };
        _paid.ValueChanged += (_, _) =>
        {
            if (!_rendering)
            {
                _presenter.SetPaidAmount(_paid.ValueOrZero);
            }
        };
        _payInFull = new CheckBox { Text = "Trả đủ", AutoSize = true, Margin = new Padding(8, 12, 16, 0) };
        _payInFull.CheckedChanged += (_, _) =>
        {
            if (!_rendering)
            {
                _presenter.SetPayInFull(_payInFull.Checked);
            }
        };
        _debt = new Label { AutoSize = true, Margin = new Padding(0, 10, 0, 0), Font = new Font(Font.FontFamily, 11, FontStyle.Bold) };
        var totalsRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 46, WrapContents = false };
        totalsRow.Controls.AddRange([
            _amounts,
            new Label { Text = "CK phiếu", AutoSize = true, Margin = new Padding(0, 12, 6, 0) }, _discount,
            _total,
            new Label { Text = "Đã trả NCC", AutoSize = true, Margin = new Padding(0, 12, 6, 0) }, _paid, _payInFull,
            _debt,
        ]);
        _status = new Label { Dock = DockStyle.Top, Height = 40 };

        _save = new ModernButton { Text = "Lưu phiếu tạm (Ctrl+S)", Variant = ButtonVariant.Secondary, IconGlyph = Glyphs.Save, Size = new Size(210, 40), Margin = new Padding(0, 0, 8, 0) };
        _save.Click += async (_, _) => await _presenter.SaveAsync(showMessage: true);
        _complete = new ModernButton { Text = "Hoàn thành nhập kho (F9)", Variant = ButtonVariant.Primary, IconGlyph = Glyphs.Accept, Size = new Size(240, 40), Margin = new Padding(0, 0, 8, 0) };
        _complete.Click += async (_, _) => await _presenter.CompleteAsync();
        var close = new ModernButton { Text = "Đóng", Variant = ButtonVariant.Ghost, Size = new Size(100, 40) };
        close.Click += (_, _) => Close();
        var actions = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false };
        actions.Controls.AddRange([_save, _complete, close]);
        var actionRow = new Panel { Dock = DockStyle.Top, Height = 44 };
        actionRow.Controls.Add(actions);

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 140, Padding = new Padding(0, 8, 0, 0) };
        bottom.Controls.Add(actionRow);
        bottom.Controls.Add(_status);
        bottom.Controls.Add(totalsRow);

        Controls.Add(_grid);
        Controls.Add(side);
        Controls.Add(bottom);
        Controls.Add(_message);
        Controls.Add(scanRow);
        Controls.Add(_supplierInfo);
        Controls.Add(headerRow);
        Controls.Add(_heading);

        FormClosing += (_, e) =>
        {
            if (DialogResult == DialogResult.OK || !_presenter.ShouldAskToSaveOnClose)
            {
                return;
            }

            var answer = ModernDialog.Show(
                this,
                "Phiếu nhập có thay đổi chưa lưu. Lưu phiếu tạm trước khi đóng?",
                GoodsReceiptEditorPresenter.Title,
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question);
            if (answer == DialogResult.Cancel)
            {
                e.Cancel = true;
            }
            else if (answer == DialogResult.Yes)
            {
                e.Cancel = true;
                _ = _presenter.SaveAndCloseAsync();
            }
        };
        Load += (_, _) =>
        {
            ((IGoodsReceiptEditorView)this).RenderHeader();
            ((IGoodsReceiptEditorView)this).RenderLines();
            _ = _presenter.LoadSupplierPricesAsync();
        };
        Shown += (_, _) =>
        {
            if (draft.SupplierId is null)
            {
                _supplier.Focus();
            }
            else
            {
                _scan.Focus();
            }
        };

        _presenter.Attach(this);
    }

    /// <summary>The draft was saved at least once (the list should reload).</summary>
    public bool Saved => _presenter.Saved;

    bool IView.IsAlive => IsAlive;

    public GoodsReceiptDraftLine? SelectedLine => _grid.GetSelected<GoodsReceiptDraftLine>();

    private ModernNumericBox[] LineBoxes => [_qty, _cost, _lineDiscount, _newPrice];

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.F2:
                _scan.Focus();
                return true;
            case Keys.F3:
                _presenter.PickProduct(_scan.Text);
                return true;
            case Keys.F4:
                _ = _presenter.AddSuggestionsAsync();
                return true;
            case Keys.F9:
                _ = _presenter.CompleteAsync();
                return true;
            case Keys.Control | Keys.S:
                _ = _presenter.SaveAsync(showMessage: true);
                return true;
            case Keys.Control | Keys.U:
                _presenter.ChangeUnit();
                return true;
            case Keys.Control | Keys.H:
                if (SelectedLine is not null)
                {
                    _expiry.Focus();
                    _expiry.SelectAll();
                }

                return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    private static Label Caption(string text) => new() { Dock = DockStyle.Top, Height = 24, Text = text, Padding = new Padding(0, 6, 0, 0) };

    private static ModernButton SmallButton(string text, string glyph, ButtonVariant variant, Action onClick)
    {
        var button = new ModernButton { Text = text, IconGlyph = glyph, Variant = variant, AutoSize = true, Height = 40, Margin = new Padding(8, 0, 0, 0) };
        button.Click += (_, _) => onClick();
        return button;
    }

    private void UpdateReference()
    {
        if (!_rendering)
        {
            _presenter.SetReference(_invoiceNo.Text, _note.Text);
        }
    }

    private void RenderSelected()
    {
        var line = SelectedLine;
        var enabled = line is not null;
        _qty.Enabled = _cost.Enabled = _lineDiscount.Enabled = _lot.Enabled = _expiry.Enabled = enabled;
        _lot.ClearValidation();
        _expiry.ClearValidation();
        _newPrice.Enabled = enabled && _presenter.Draft.CanChangePrices;
        _applyLine.Enabled = _removeLine.Enabled = enabled;
        _changeUnit.Enabled = GoodsReceiptEditorPresenter.CanChangeUnit(line);
        _costCaption.Text = GoodsReceiptEditorPresenter.CostCaption(line);
        _newPriceCaption.Text = _presenter.NewPriceCaptionFor(line);
        foreach (var box in LineBoxes)
        {
            box.ClearValidation();
        }

        _lineTitle.Text = GoodsReceiptEditorPresenter.LineTitle(line);
        _lineInfo.Text = GoodsReceiptEditorPresenter.LineInfo(line);
        if (line is null)
        {
            _qty.Value = _cost.Value = _lineDiscount.Value = _newPrice.Value = null;
            _lot.Text = _expiry.Text = string.Empty;
        }
        else
        {
            _qty.SuffixText = line.Unit;
            _qty.Value = line.Quantity;
            _cost.Value = line.UnitCost;
            _lineDiscount.Value = line.DiscountAmount;
            _newPrice.Value = line.NewSellPrice;
            _lot.Text = line.LotNumber ?? string.Empty;
            _expiry.Text = ExpiryDateText.Format(line.ExpiryDate);
        }

        RenderPreview(line);
    }

    private void RenderPreview(GoodsReceiptDraftLine? line)
    {
        var (text, tone) = GoodsReceiptEditorPresenter.LinePreview(line);
        _linePreview.Text = text;
        _linePreview.ForeColor = tone.ToColor(ThemeManager.Current.Colors);
    }

    private void OnCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || _grid.InnerGrid.Rows[e.RowIndex].Tag is not GoodsReceiptDraftLine line || e.CellStyle is not { } style)
        {
            return;
        }

        var tone = GoodsReceiptEditorPresenter.CellTone(line, _grid.Columns[e.ColumnIndex].DataPropertyName);
        if (tone != Tone.Normal)
        {
            style.ForeColor = tone.ToColor(ThemeManager.Current.Colors);
        }
    }

    // ---- IGoodsReceiptEditorView ------------------------------------------------------------------------

    void IGoodsReceiptEditorView.RenderHeader()
    {
        _rendering = true;
        try
        {
            Text = _presenter.WindowTitle;
            _heading.Text = _presenter.Heading;
            _supplier.SelectedValue = _presenter.Draft.SupplierId;
            if (_presenter.Draft.SupplierId is null)
            {
                _supplier.SelectedIndex = -1;
            }

            _invoiceNo.Text = _presenter.Draft.SupplierInvoiceNo ?? string.Empty;
            _note.Text = _presenter.Draft.Note ?? string.Empty;
        }
        finally
        {
            _rendering = false;
        }

        _supplierInfo.Text = _presenter.SupplierInfo;
    }

    void IGoodsReceiptEditorView.RenderLines(GoodsReceiptDraftLine? select)
    {
        var keep = select ?? SelectedLine;
        _grid.SetItems(_presenter.Draft.Lines);
        if (keep is not null)
        {
            _grid.SelectItem(keep);
        }

        RenderSelected();
        ((IGoodsReceiptEditorView)this).RenderTotals();
    }

    void IGoodsReceiptEditorView.RenderTotals()
    {
        var draft = _presenter.Draft;
        var colors = ThemeManager.Current.Colors;
        _rendering = true;
        try
        {
            _amounts.Text = _presenter.AmountsText;
            if (!_discount.ContainsFocus)
            {
                _discount.Value = draft.DiscountAmount;
            }

            _total.Text = _presenter.TotalText;
            _payInFull.Checked = draft.PayInFull;
            if (draft.PayInFull || !_paid.ContainsFocus)
            {
                _paid.Value = draft.PaidAmount;
            }

            var (debtText, debtTone) = _presenter.DebtLine;
            _debt.Text = debtText;
            _debt.ForeColor = debtTone.ToColor(colors);
            var (statusText, statusTone) = _presenter.Status;
            _status.Text = statusText;
            _status.ForeColor = statusTone.ToColor(colors);

            _save.Enabled = _complete.Enabled = _presenter.CanSave;
            _heading.Text = _presenter.Heading;
            Text = _presenter.WindowTitle;
            RenderPreview(SelectedLine);
            _grid.RefreshFields();
        }
        finally
        {
            _rendering = false;
        }
    }

    GoodsReceiptLineEdit IGoodsReceiptEditorView.ReadLineInput()
    {
        foreach (var box in LineBoxes)
        {
            box.Commit();
            box.ClearValidation();
        }

        _lot.ClearValidation();
        _expiry.ClearValidation();
        return new GoodsReceiptLineEdit(_qty.ValueOrZero, _cost.ValueOrZero, _lineDiscount.ValueOrZero, _newPrice.Value, _lot.Text, _expiry.Text);
    }

    void IGoodsReceiptEditorView.ShowLineError(GoodsReceiptLineField field, string message)
    {
        if (field is GoodsReceiptLineField.LotNumber or GoodsReceiptLineField.ExpiryDate)
        {
            var box = field == GoodsReceiptLineField.LotNumber ? _lot : _expiry;
            box.SetError(message);
            box.Focus();
            return;
        }

        ModernNumericBox target = field switch
        {
            GoodsReceiptLineField.Quantity => _qty,
            GoodsReceiptLineField.Discount => _lineDiscount,
            GoodsReceiptLineField.NewSellPrice => _newPrice,
            _ => _cost,
        };
        target.SetError(message);
        target.Focus();
    }

    void IGoodsReceiptEditorView.ShowMessage(string message, Tone tone)
    {
        _message.Text = message;
        _message.ForeColor = tone.ToColor(ThemeManager.Current.Colors, ThemeManager.Current.Colors.TextSecondary);
    }

    void IGoodsReceiptEditorView.Beep() => System.Media.SystemSounds.Beep.Play();

    void IGoodsReceiptEditorView.FocusScan(bool clear)
    {
        if (clear)
        {
            _scan.Clear();
        }

        _scan.Focus();
    }

    void IGoodsReceiptEditorView.FocusLineEditor()
    {
        if (SelectedLine is not null)
        {
            _qty.Focus();
            _qty.SelectAll();
        }
    }

    void IGoodsReceiptEditorView.FocusNextLineField()
    {
        ModernNumericBox? next =
            _qty.ContainsFocus ? _cost
            : _cost.ContainsFocus ? _lineDiscount
            : _lineDiscount.ContainsFocus && _presenter.Draft.CanChangePrices ? _newPrice
            : null;
        if (next is null)
        {
            _scan.Focus();
            return;
        }

        next.Focus();
        next.SelectAll();
    }

    StockItem? IGoodsReceiptEditorView.PickProduct(IReadOnlyList<StockItem> catalog, string search)
    {
        using var dialog = new CatalogPickerDialog(catalog, search);
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedProduct : null;
    }

    void IGoodsReceiptEditorView.SetBusy(bool busy)
    {
        UseWaitCursor = busy;
        _save.Enabled = _complete.Enabled = _presenter.CanSave;
    }

    void IGoodsReceiptEditorView.ShowCompletion(GoodsReceiptCompletion completion, string supplierName)
    {
        using var summary = new GoodsReceiptCompletionForm(completion, supplierName);
        summary.ShowDialog(this);
    }

    void IGoodsReceiptEditorView.CloseEditor()
    {
        DialogResult = DialogResult.OK;
    }

    void IView.ShowWarning(string message, string title) => ShowWarning(message, title);

    void IView.ShowInfo(string message, string title) => ShowInfo(message, title);

    bool IView.Confirm(string message, string title, string confirmText, bool danger) =>
        Confirm(message, title, confirmText, "Xem lại", danger: danger);

    void IView.ToastSuccess(string message, string? title) => ToastSuccess(message, title);

    void IView.ToastError(string message, string? title) => ToastError(message, title);
}
