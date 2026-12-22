using GroceryPOS.Application.Inventory;
using GroceryPOS.Application.Purchasing;
using GroceryPOS.Domain.Sales;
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
/// Trả hàng nhà cung cấp: type or scan a goods receipt number (PN…) to return against it – every line listed with
/// received / already returned / stock and the landed cost as the price cap – or pick a supplier for a free return
/// and scan products from stock. Per line quantity and return price; settlement offsets the debt first ("Cấn trừ
/// công nợ trước") or takes a typed amount back in cash/transfer; reason chips and note; F9 posts the return.
/// Passive MVP view of <see cref="SupplierReturnEditorPresenter"/>; the state lives in its <see cref="SupplierReturnSheet"/>.
/// </summary>
internal sealed class SupplierReturnEditorForm : BaseForm, ISupplierReturnEditorView
{
    private readonly SupplierReturnEditorPresenter _presenter;
    private Font? _boldCellFont;

    private readonly ModernTextBox _receiptCode;
    private readonly ModernComboBox _supplier;
    private readonly Label _modeInfo;
    private readonly ModernTextBox _scan;
    private readonly ModernButton _search;
    private readonly ModernButton _all;
    private readonly Label _message;
    private readonly ModernDataGrid _grid;

    private readonly Label _lineTitle;
    private readonly Label _lineInfo;
    private readonly ModernNumericBox _qty;
    private readonly ModernCurrencyBox _price;
    private readonly ModernButton _changeUnit;
    private readonly Label _priceCaption;
    private readonly ModernButton _applyLine;
    private readonly ModernButton _removeLine;

    private readonly Label _totals;
    private readonly CheckBox _autoSettle;
    private readonly ModernCurrencyBox _refund;
    private readonly RadioButton _cash;
    private readonly RadioButton _transfer;
    private readonly Label _debt;
    private readonly ModernTextBox _reason;
    private readonly ModernTextBox _note;
    private readonly Label _status;
    private readonly ModernButton _submit;
    private bool _rendering;

    public SupplierReturnEditorForm(SupplierReturnEditorPresenter presenter, string? receiptCode = null, int? supplierId = null)
    {
        _presenter = presenter;

        Text = SupplierReturnEditorPresenter.Title;
        MinimizeBox = false;
        ClientSize = new Size(1280, 780);
        MinimumSize = new Size(1080, 640);
        Padding = new Padding(20);

        // ---- Mode: by receipt or free return to a supplier ----------------------------------------------
        var heading = new Label { Dock = DockStyle.Top, Height = 34, Font = new Font(Font.FontFamily, 13, FontStyle.Bold), Text = "Phiếu trả hàng nhà cung cấp" };
        _receiptCode = new ModernTextBox { Width = 300, IconGlyph = Glyphs.Document, PlaceholderText = "Số phiếu nhập (PN…) rồi Enter", MaxLength = 32, ReserveMessageSpace = false };
        _receiptCode.EnterPressed += async (_, _) => await _presenter.LoadReceiptAsync(_receiptCode.Text);
        _supplier = new ModernComboBox
        {
            Width = 340,
            DropDownStyle = ComboBoxStyle.DropDown,
            FilterAsYouType = true,
            LimitToList = true,
            PlaceholderText = "…hoặc chọn NCC để trả không theo phiếu",
            IconGlyph = Glyphs.People,
            ReserveMessageSpace = false,
            DisplayMember = nameof(SupplierReturnSupplierOption.Display),
            ValueMember = nameof(SupplierReturnSupplierOption.Id),
            DataSource = presenter.SupplierOptions.ToList(),
            Margin = new Padding(12, 0, 0, 0),
        };
        _supplier.SelectedIndexChanged += async (_, _) =>
        {
            if (!_rendering && _supplier.SelectedValue is int id)
            {
                await _presenter.StartFreeReturnAsync(id);
            }
        };
        var modeRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, WrapContents = false };
        modeRow.Controls.AddRange([_receiptCode, _supplier]);
        _modeInfo = new Label { Dock = DockStyle.Top, Height = 22, ForeColor = SystemColors.GrayText };

        // ---- Scan row -----------------------------------------------------------------------------------
        _scan = new ModernTextBox { Width = 380, IconGlyph = Glyphs.Barcode, PlaceholderText = "Quét mã vạch / mã SP (6*mã = 6 cái)  F2", ReserveMessageSpace = false };
        _scan.EnterPressed += (_, _) => _presenter.Scan(_scan.Text);
        _search = SmallButton("Tìm SP (F3)", Glyphs.Search, () => _presenter.PickProduct(_scan.Text));
        _all = SmallButton("Trả hết theo phiếu (F7)", Glyphs.Return, _presenter.ReturnAll);
        var scanRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 52, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };
        scanRow.Controls.AddRange([_scan, _search, _all]);
        _message = new Label { Dock = DockStyle.Top, Height = 24, ForeColor = SystemColors.GrayText };

        // ---- Lines grid ---------------------------------------------------------------------------------
        _grid = new ModernDataGrid { Dock = DockStyle.Fill, EmptyText = "Nhập số phiếu nhập, hoặc chọn nhà cung cấp rồi quét mã sản phẩm cần trả.", PageSize = 200, ShowPager = false };
        _grid.AddTextColumn(nameof(SupplierReturnSheetLine.ProductCode), "Mã SP", width: 90);
        _grid.AddTextColumn(nameof(SupplierReturnSheetLine.ProductName), "Tên sản phẩm");
        _grid.AddTextColumn(nameof(SupplierReturnSheetLine.UnitDisplay), "ĐVT trả", width: 110);
        _grid.AddNumberColumn(nameof(SupplierReturnSheetLine.ReceivedQuantity), "SL nhập", width: 80, decimals: 3);
        _grid.AddNumberColumn(nameof(SupplierReturnSheetLine.ReturnedBefore), "Đã trả", width: 75, decimals: 3);
        _grid.AddNumberColumn(nameof(SupplierReturnSheetLine.StockQuantity), "Tồn", width: 75, decimals: 3);
        _grid.AddNumberColumn(nameof(SupplierReturnSheetLine.Quantity), "SL trả", width: 80, decimals: 3);
        _grid.AddMoneyColumn(nameof(SupplierReturnSheetLine.UnitPrice), "Giá trả", width: 105);
        _grid.AddMoneyColumn(nameof(SupplierReturnSheetLine.Amount), "Thành tiền", width: 120);
        _grid.AddMoneyColumn(nameof(SupplierReturnSheetLine.CostPrice), "Giá vốn", width: 100);
        _grid.AddTextColumn(nameof(SupplierReturnSheetLine.LimitText), "Lưu ý", width: 120);
        _grid.SelectionChanged += (_, _) => RenderSelected();
        _grid.RowActivated += (_, _) => ((ISupplierReturnEditorView)this).FocusLineEditor();
        _grid.InnerGrid.CellFormatting += OnCellFormatting;
        _grid.InnerGrid.KeyDown += (_, e) =>
        {
            if (SelectedLine is null)
            {
                return;
            }

            switch (e.KeyCode)
            {
                case Keys.Delete:
                    _presenter.RemoveSelected();
                    break;
                case Keys.Space:
                    _presenter.ToggleSelected();
                    break;
                case Keys.Add or Keys.Oemplus:
                    _presenter.StepSelected(1);
                    break;
                case Keys.Subtract or Keys.OemMinus:
                    _presenter.StepSelected(-1);
                    break;
                default:
                    return;
            }

            e.Handled = true;
            e.SuppressKeyPress = true;
        };

        // ---- Right: line editor -------------------------------------------------------------------------
        _lineTitle = new Label { Dock = DockStyle.Top, Height = 44, Font = new Font(Font.FontFamily, 10, FontStyle.Bold), Text = SupplierReturnEditorPresenter.LineTitle(null) };
        _lineInfo = new Label { Dock = DockStyle.Top, Height = 84, ForeColor = SystemColors.GrayText };
        _qty = new ModernNumericBox { Dock = DockStyle.Top, DecimalPlaces = 3, Minimum = 0, Maximum = 1_000_000, Enabled = false };
        _price = new ModernCurrencyBox { Dock = DockStyle.Top, Minimum = 0, Maximum = 1_000_000_000, Enabled = false };
        _qty.EnterPressed += (_, _) => _presenter.ApplyLine(nextToPrice: true);
        _price.EnterPressed += (_, _) => _presenter.ApplyLine(nextToPrice: false);
        _applyLine = new ModernButton { Text = "Ghi dòng (Enter)", Variant = ButtonVariant.Primary, IconGlyph = Glyphs.Accept, Width = 260, Height = 38, Margin = new Padding(0, 0, 0, 6), Enabled = false };
        _applyLine.Click += (_, _) => _presenter.ApplyLine(nextToPrice: false);
        _changeUnit = new ModernButton { Text = "Đổi đơn vị (Ctrl+U)", Variant = ButtonVariant.Secondary, IconGlyph = Glyphs.Refresh, Width = 260, Height = 38, Margin = new Padding(0, 0, 0, 6), Enabled = false };
        _changeUnit.Click += (_, _) => _presenter.ChangeUnitSelected();
        _removeLine = new ModernButton { Text = "Bỏ dòng (Del)", Variant = ButtonVariant.Ghost, IconGlyph = Glyphs.Delete, Width = 260, Height = 38, Enabled = false };
        _removeLine.Click += (_, _) => _presenter.RemoveSelected();
        var lineButtons = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 140, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(0, 8, 0, 0) };
        lineButtons.Controls.AddRange([_applyLine, _changeUnit, _removeLine]);

        var side = new Panel { Dock = DockStyle.Right, Width = 280, Padding = new Padding(16, 0, 0, 0) };
        side.Controls.Add(lineButtons);
        side.Controls.Add(_price);
        _priceCaption = Caption(SupplierReturnEditorPresenter.PriceCaption(null));
        side.Controls.Add(_priceCaption);
        side.Controls.Add(_qty);
        side.Controls.Add(Caption("Số lượng trả"));
        side.Controls.Add(_lineInfo);
        side.Controls.Add(_lineTitle);

        // ---- Bottom: totals, settlement, reason, actions ------------------------------------------------
        _totals = new Label { Dock = DockStyle.Top, Height = 30, Font = new Font(Font.FontFamily, 11, FontStyle.Bold) };

        _autoSettle = new CheckBox { Text = "Cấn trừ công nợ trước", AutoSize = true, Checked = true, Margin = new Padding(0, 12, 16, 0) };
        _autoSettle.CheckedChanged += (_, _) =>
        {
            if (!_rendering)
            {
                _presenter.SetAutoSettle(_autoSettle.Checked);
            }
        };
        _refund = new ModernCurrencyBox { Width = 150, Minimum = 0, Maximum = 10_000_000_000, ReserveMessageSpace = false };
        _refund.ValueChanged += (_, _) =>
        {
            if (!_rendering && _refund.ContainsFocus)
            {
                _presenter.SetRefundAmount(_refund.ValueOrZero);
            }
        };
        _cash = new RadioButton { Text = "Tiền mặt", AutoSize = true, Checked = true, Margin = new Padding(12, 12, 0, 0) };
        _transfer = new RadioButton { Text = "Chuyển khoản", AutoSize = true, Margin = new Padding(8, 12, 16, 0) };
        _cash.CheckedChanged += (_, _) =>
        {
            if (!_rendering)
            {
                _presenter.SetRefundByCash(_cash.Checked);
            }
        };
        _debt = new Label { AutoSize = true, Margin = new Padding(0, 10, 0, 0), Font = new Font(Font.FontFamily, 10, FontStyle.Bold) };
        var settleRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 46, WrapContents = false };
        settleRow.Controls.AddRange([
            _autoSettle,
            new Label { Text = "NCC hoàn tiền", AutoSize = true, Margin = new Padding(0, 12, 6, 0) }, _refund,
            _cash, _transfer, _debt,
        ]);

        _reason = new ModernTextBox { Width = 300, PlaceholderText = "Lý do trả hàng (bắt buộc)", MaxLength = 200, ReserveMessageSpace = false };
        _reason.InnerTextBox.TextChanged += (_, _) =>
        {
            if (!_rendering)
            {
                _presenter.SetReason(_reason.Text);
            }
        };
        var reasonRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 46, WrapContents = false };
        reasonRow.Controls.Add(_reason);
        foreach (var reason in SupplierReturnSheet.QuickReasons)
        {
            var chip = new ModernButton { Text = reason, Variant = ButtonVariant.Ghost, AutoSize = true, Height = 32, Margin = new Padding(6, 4, 0, 0) };
            chip.Click += (_, _) => _reason.Text = reason;
            reasonRow.Controls.Add(chip);
        }

        _note = new ModernTextBox { Dock = DockStyle.Top, PlaceholderText = "Ghi chú (người nhận hàng của NCC, biển số xe…)", MaxLength = 500, ReserveMessageSpace = false };
        _note.InnerTextBox.TextChanged += (_, _) =>
        {
            if (!_rendering)
            {
                _presenter.SetNote(_note.Text);
            }
        };
        _status = new Label { Dock = DockStyle.Top, Height = 34, Padding = new Padding(0, 6, 0, 0) };

        _submit = new ModernButton { Text = "Trả hàng (F9)", Variant = ButtonVariant.Primary, IconGlyph = Glyphs.Return, Size = new Size(180, 40), Margin = new Padding(0, 0, 8, 0), Enabled = false };
        _submit.Click += async (_, _) => await _presenter.SubmitAsync();
        var close = new ModernButton { Text = "Đóng", Variant = ButtonVariant.Ghost, Size = new Size(100, 40) };
        close.Click += (_, _) => Close();
        var actions = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false };
        actions.Controls.AddRange([_submit, close]);
        var actionRow = new Panel { Dock = DockStyle.Top, Height = 44 };
        actionRow.Controls.Add(actions);

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 260, Padding = new Padding(0, 8, 0, 0) };
        bottom.Controls.Add(actionRow);
        bottom.Controls.Add(_status);
        bottom.Controls.Add(_note);
        bottom.Controls.Add(reasonRow);
        bottom.Controls.Add(settleRow);
        bottom.Controls.Add(_totals);

        Controls.Add(_grid);
        Controls.Add(side);
        Controls.Add(bottom);
        Controls.Add(_message);
        Controls.Add(scanRow);
        Controls.Add(_modeInfo);
        Controls.Add(modeRow);
        Controls.Add(heading);

        Disposed += (_, _) => _boldCellFont?.Dispose();
        FormClosing += (_, e) =>
        {
            if (DialogResult != DialogResult.OK && _presenter.ShouldConfirmClose
                && !Confirm("Phiếu trả hàng chưa được lưu. Đóng và bỏ phiếu này?", Text, "Bỏ phiếu", "Tiếp tục sửa", danger: true))
            {
                e.Cancel = true;
            }
        };
        Load += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(receiptCode))
            {
                _receiptCode.Text = receiptCode;
            }

            await _presenter.StartAsync(receiptCode, supplierId);
        };
        Shown += (_, _) =>
        {
            if (_presenter.Sheet is null)
            {
                _receiptCode.Focus();
            }
            else
            {
                _scan.Focus();
            }
        };

        _presenter.Attach(this);
    }

    /// <summary>The posted return (set after a successful F9).</summary>
    public SupplierReturnReceipt? Posted => _presenter.Posted;

    bool IView.IsAlive => IsAlive;

    public SupplierReturnSheetLine? SelectedLine => _grid.GetSelected<SupplierReturnSheetLine>();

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
            case Keys.F7:
                _presenter.ReturnAll();
                return true;
            case Keys.F9:
                _ = _presenter.SubmitAsync();
                return true;
            case Keys.Control | Keys.U:
                _presenter.ChangeUnitSelected();
                return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    private static Label Caption(string text) => new() { Dock = DockStyle.Top, Height = 24, Text = text, Padding = new Padding(0, 6, 0, 0) };

    private static ModernButton SmallButton(string text, string glyph, Action onClick)
    {
        var button = new ModernButton { Text = text, IconGlyph = glyph, Variant = ButtonVariant.Secondary, AutoSize = true, Height = 40, Margin = new Padding(8, 0, 0, 0) };
        button.Click += (_, _) => onClick();
        return button;
    }

    private void RenderSelected()
    {
        var line = SelectedLine;
        _qty.Enabled = _price.Enabled = _applyLine.Enabled = SupplierReturnEditorPresenter.CanEditLine(line);
        _removeLine.Enabled = line is not null;
        _changeUnit.Enabled = SupplierReturnEditorPresenter.CanChangeUnit(line);
        _priceCaption.Text = SupplierReturnEditorPresenter.PriceCaption(line);
        _qty.ClearValidation();
        _price.ClearValidation();
        _lineTitle.Text = SupplierReturnEditorPresenter.LineTitle(line);
        _lineInfo.Text = SupplierReturnEditorPresenter.LineInfo(line);
        if (line is null)
        {
            _qty.Value = _price.Value = null;
            return;
        }

        _qty.SuffixText = line.Unit;
        _qty.Maximum = Math.Max(0, line.MaxQuantity);
        _qty.Value = line.Quantity;
        _price.Value = line.UnitPrice;
    }

    private void OnCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || _grid.InnerGrid.Rows[e.RowIndex].Tag is not SupplierReturnSheetLine line || e.CellStyle is not { } style)
        {
            return;
        }

        var property = _grid.Columns[e.ColumnIndex].DataPropertyName;
        var tone = SupplierReturnEditorPresenter.CellTone(line, property);
        if (tone != Tone.Normal)
        {
            var colors = ThemeManager.Current.Colors;
            style.ForeColor = tone == Tone.Info ? colors.Primary : tone.ToColor(colors);
        }

        if (SupplierReturnEditorPresenter.IsCellBold(line, property))
        {
            style.Font = _boldCellFont ??= new Font(_grid.InnerGrid.Font, FontStyle.Bold);
        }
    }

    // ---- ISupplierReturnEditorView ----------------------------------------------------------------------

    void ISupplierReturnEditorView.RenderHeader()
    {
        _rendering = true;
        try
        {
            _modeInfo.Text = _presenter.ModeInfo;
            if (_presenter.SelectedSupplierId is { } supplierId)
            {
                _supplier.SelectedValue = supplierId;
                _receiptCode.Text = string.Empty;
            }
            else
            {
                _supplier.SelectedIndex = -1;
                if (_presenter.Sheet?.Receipt is { } receipt)
                {
                    _receiptCode.Text = receipt.Code;
                }
            }

            _all.Visible = _presenter.IsAgainstReceipt;
            _scan.Enabled = _search.Enabled = _presenter.CanScan;
            _grid.Columns[nameof(SupplierReturnSheetLine.ReceivedQuantity)].Visible = _presenter.ShowReceiptColumns;
            _grid.Columns[nameof(SupplierReturnSheetLine.ReturnedBefore)].Visible = _presenter.ShowReceiptColumns;
        }
        finally
        {
            _rendering = false;
        }
    }

    void ISupplierReturnEditorView.RenderLines(SupplierReturnSheetLine? select)
    {
        var keep = select ?? SelectedLine;
        _grid.SetItems(_presenter.Sheet?.Lines ?? []);
        if (keep is not null)
        {
            _grid.SelectItem(keep);
        }

        RenderSelected();
        ((ISupplierReturnEditorView)this).RenderTotals();
    }

    void ISupplierReturnEditorView.RenderTotals()
    {
        var colors = ThemeManager.Current.Colors;
        _rendering = true;
        try
        {
            var (totalsText, totalsTone) = _presenter.TotalsLine;
            _totals.Text = totalsText;
            _totals.ForeColor = totalsTone.ToColor(colors, colors.TextPrimary);
            if (_presenter.Sheet is { } sheet)
            {
                _autoSettle.Checked = sheet.AutoSettle;
                if (sheet.AutoSettle || !_refund.ContainsFocus)
                {
                    _refund.Value = sheet.RefundAmount;
                }

                _cash.Checked = sheet.RefundMethod == PaymentMethod.Cash;
                _transfer.Checked = !_cash.Checked;
                if (!_reason.ContainsFocus)
                {
                    _reason.Text = sheet.Reason ?? string.Empty;
                }

                if (!_note.ContainsFocus)
                {
                    _note.Text = sheet.Note ?? string.Empty;
                }
            }

            _cash.Enabled = _transfer.Enabled = _presenter.CanChooseRefundMethod;
            var (debtText, debtTone) = _presenter.DebtLine;
            _debt.Text = debtText;
            _debt.ForeColor = debtTone.ToColor(colors, colors.TextSecondary);
            var (statusText, statusTone) = _presenter.Status;
            _status.Text = statusText;
            _status.ForeColor = statusTone.ToColor(colors);
            _submit.Enabled = _presenter.CanSubmit;
            _grid.RefreshFields();
        }
        finally
        {
            _rendering = false;
        }
    }

    SupplierReturnLineEdit ISupplierReturnEditorView.ReadLineInput()
    {
        _qty.Commit();
        _price.Commit();
        _qty.ClearValidation();
        _price.ClearValidation();
        return new SupplierReturnLineEdit(_qty.ValueOrZero, _price.ValueOrZero);
    }

    void ISupplierReturnEditorView.ShowPriceError(string message)
    {
        _price.SetError(message);
        _price.Focus();
    }

    void ISupplierReturnEditorView.ShowReceiptError(string? message)
    {
        if (message is null)
        {
            _receiptCode.ClearValidation();
        }
        else
        {
            _receiptCode.SetError(message);
        }
    }

    void ISupplierReturnEditorView.ShowMessage(string message, Tone tone)
    {
        _message.Text = message;
        _message.ForeColor = tone.ToColor(ThemeManager.Current.Colors, ThemeManager.Current.Colors.TextSecondary);
    }

    void ISupplierReturnEditorView.Beep() => System.Media.SystemSounds.Beep.Play();

    void ISupplierReturnEditorView.FocusScan(bool clear)
    {
        if (clear)
        {
            _scan.Clear();
        }

        _scan.Focus();
    }

    void ISupplierReturnEditorView.FocusLineEditor()
    {
        if (SelectedLine is not null)
        {
            _qty.Focus();
            _qty.SelectAll();
        }
    }

    void ISupplierReturnEditorView.FocusPrice()
    {
        _price.Focus();
        _price.SelectAll();
    }

    void ISupplierReturnEditorView.FocusGrid() => _grid.Focus();

    StockItem? ISupplierReturnEditorView.PickProduct(IReadOnlyList<StockItem> choices, string search)
    {
        using var dialog = new CatalogPickerDialog(choices, search);
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedProduct : null;
    }

    void ISupplierReturnEditorView.SetBusy(bool busy)
    {
        UseWaitCursor = busy;
        _submit.Enabled = _presenter.CanSubmit;
    }

    void ISupplierReturnEditorView.CloseEditor()
    {
        DialogResult = DialogResult.OK;
    }

    void IView.ShowWarning(string message, string title) => ShowWarning(message, title);

    void IView.ShowInfo(string message, string title) => ShowInfo(message, title);

    bool IView.Confirm(string message, string title, string confirmText, bool danger) =>
        Confirm(message, title, confirmText, "Quay lại", danger: danger);

    void IView.ToastSuccess(string message, string? title) => ToastSuccess(message, title);

    void IView.ToastError(string message, string? title) => ToastError(message, title);
}
