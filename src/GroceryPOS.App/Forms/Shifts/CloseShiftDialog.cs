using System.Globalization;
using GroceryPOS.Application.Formatting;
using GroceryPOS.Application.Shifts;
using GroceryPOS.Presentation.Mvp;
using GroceryPOS.Presentation.Shifts;
using GroceryPOS.UI.Controls.Buttons;
using GroceryPOS.UI.Controls.Display;
using GroceryPOS.UI.Controls.Display.Core;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Forms.Core;
using GroceryPOS.UI.Controls.Inputs;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms.Shifts;

/// <summary>
/// Kết ca: count sheet by denomination (or one typed total), live variance against the system's expected cash,
/// cash left for the next shift and the hand-over amount. Passive MVP view of <see cref="CloseShiftPresenter"/>; the
/// state lives in its <see cref="CashCountSheet"/>. "Kết ca" stays disabled while the sheet has a blocker. Enter moves
/// down the count sheet (Ctrl+S closes the shift), and closing the window after counting asks first. On success
/// <see cref="ClosedShift"/> holds the frozen report. Laid out from its content (<see cref="FormColumns"/>,
/// <see cref="FormStack"/>, <see cref="FormCellRow"/>): a large Windows text size or a long blocker message makes the
/// window taller instead of cutting the count sheet or the reconciliation card off.
/// </summary>
internal sealed class CloseShiftDialog : BaseEditDialog, ICloseShiftView
{
    private const int BodyWidth = 752;

    private readonly CloseShiftPresenter _presenter;
    private readonly CashCountSheet _sheet;
    private readonly FormNote _header;
    private readonly FormInfoRow _expected;
    private readonly Dictionary<decimal, ModernNumericBox> _countBoxes = new();
    private readonly Dictionary<decimal, FormNote> _amountLabels = new();
    private readonly ModernSegmentedControl _mode;
    private readonly FormStack _sheetColumn;
    private readonly FormStack _denominationPanel;
    private readonly ModernCurrencyBox _typedTotal;
    private readonly FormInfoRow _counted;
    private readonly FormInfoRow _noteCount;
    private readonly ModernBadge _variance;
    private readonly FormInfoRow _varianceAmount;
    private readonly ModernCurrencyBox _left;
    private readonly FormNote _handedOver;
    private readonly ModernTextBox _note;
    private readonly FormNote _blocker;
    private bool _syncing;

    public CloseShiftDialog(CloseShiftPresenter presenter)
        : base(presenter.Title, contentWidth: BodyWidth)
    {
        _presenter = presenter;
        _sheet = presenter.Sheet;
        SaveText = presenter.SaveText;
        AcceptButton = null; // Enter walks down the count sheet instead of closing the shift

        _header = AddNote(presenter.HeaderLine, NoteTone.Muted);
        var body = AddField(null, new FormColumns { LeftPercent = 50, Gap = 28 }, fullWidth: true, track: false);

        // ---- Count sheet (left) -------------------------------------------------------------------
        _sheetColumn = body.LeftColumn;
        _mode = _sheetColumn.Add(new ModernSegmentedControl());
        _mode.SetItems(["Đếm theo mệnh giá", "Nhập tổng tiền"]);
        _mode.SelectedIndexChanged += (_, _) =>
            _sheet.SetMode(_mode.SelectedIndex == 0 ? CashCountMode.ByDenomination : CashCountMode.TypedTotal);

        _denominationPanel = _sheetColumn.Add(new FormStack { Gap = 4 }, gapBefore: 12);
        var header = _denominationPanel.Add(new FormCellRow());
        header.Add(new FormNote { Text = "Mệnh giá", Tone = NoteTone.Muted }, 3);
        header.Add(new FormNote { Text = "Số tờ", Tone = NoteTone.Muted }, 3);
        header.Add(new FormNote { Text = "Thành tiền", Tone = NoteTone.Muted, TextAlign = ContentAlignment.TopRight }, 4);
        foreach (var denomination in _sheet.Denominations)
        {
            var row = _denominationPanel.Add(new FormCellRow());
            row.Add(new FormNote { Text = Vnd.Format(denomination), TextStyle = FontStyle.Bold }, 3);
            var box = row.Add(
                new ModernNumericBox
                {
                    DecimalPlaces = 0,
                    Minimum = 0,
                    Maximum = 100_000,
                    AllowThousandsShortcut = false,
                    ReserveMessageSpace = false,
                    SuffixText = "tờ",
                },
                3);
            var amount = row.Add(new FormNote { TextAlign = ContentAlignment.TopRight }, 4);
            var current = denomination;
            box.ValueChanged += (_, _) =>
            {
                if (!_syncing)
                {
                    _sheet.SetCount(current, (int)box.ValueOrZero);
                }
            };
            box.KeyDown += (_, e) => MoveFocusOnEnter(e, current);
            _countBoxes[denomination] = box;
            _amountLabels[denomination] = amount;
        }

        _typedTotal = _sheetColumn.Add(new ModernCurrencyBox { PlaceholderText = "Tổng tiền mặt thực đếm" }, gapBefore: 12);
        _typedTotal.ValueChanged += (_, _) =>
        {
            if (!_syncing)
            {
                _sheet.SetTypedTotal(_typedTotal.ValueOrZero);
            }
        };

        // ---- Summary (right) ----------------------------------------------------------------------
        var summary = body.RightColumn;
        var card = summary.Add(new ModernCard { Title = "Đối chiếu tiền mặt" });
        var rows = new FormStack { Gap = 6 };
        card.Controls.Add(rows);
        FormInfoRow Row(string caption, bool bold = true)
        {
            var row = rows.Add(new FormInfoRow
            {
                Caption = caption,
                MaxCaptionPercent = 60,
                ValueAlignment = HorizontalAlignment.Right,
                ValueTextStyle = bold ? FontStyle.Bold : FontStyle.Regular,
            });
            return row;
        }

        _expected = Row("Tiền mặt theo hệ thống");
        _counted = Row("Tiền mặt thực đếm");
        _noteCount = Row("Số tờ đã đếm", bold: false);
        _varianceAmount = Row("Chênh lệch");
        _variance = rows.Add(new ModernBadge(), stretch: false, alignment: StackAlignment.Right);
        FitCardToContent(card, rows);

        summary.Add(new FormNote { Text = "Để lại két cho ca sau" }, gapBefore: 16);
        var leaveRow = summary.Add(new FormCellRow(), gapBefore: 4);
        _left = leaveRow.Add(new ModernCurrencyBox { ReserveMessageSpace = false }, 1);
        _left.ValueChanged += (_, _) =>
        {
            if (!_syncing)
            {
                _sheet.SetCashLeftInDrawer(_left.ValueOrZero);
            }
        };
        var leaveAll = leaveRow.Add(new ModernButton { Text = "Để lại tất cả", Variant = ButtonVariant.Secondary, Width = 116, TabStop = false }, 0);
        leaveAll.Click += (_, _) => _sheet.LeaveAll();

        summary.Add(new FormNote { Text = "Bàn giao (thực đếm − để lại két)" }, gapBefore: 12);
        _handedOver = summary.Add(new FormNote { FontRole = FontRole.Title, TextStyle = FontStyle.Bold }, gapBefore: 2);

        summary.Add(new FormNote { Text = "Ghi chú" }, gapBefore: 12);
        _note = summary.Add(new ModernTextBox { MaxLength = 500, ReserveMessageSpace = false, PlaceholderText = "Bắt buộc khi chênh lệch lớn" }, gapBefore: 4);
        _note.InnerTextBox.TextChanged += (_, _) => _sheet.SetNote(_note.Text);
        _note.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && e.Modifiers == Keys.None)
            {
                e.SuppressKeyPress = true;
                SaveButton.Focus();
            }
        };

        _blocker = summary.Add(new FormNote { Tone = NoteTone.Warning, MinLines = 0 });

        // Unsaved work = anything counted or typed since the dialog opened.
        Changes.Track("count", () => string.Create(CultureInfo.InvariantCulture, $"{_sheet.Mode}|{_sheet.Counted}|{_sheet.CashLeftInDrawer}|{_note.Text.Trim()}"));

        _sheet.Changed += (_, _) => Render();
        _presenter.Attach(this);
        Render();
    }

    public ShiftSummaryDto? ClosedShift => _presenter.ClosedShift;

    bool IView.IsAlive => IsAlive;

    protected override bool CanSave => _sheet.CanClose;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        var first = _countBoxes[_sheet.Denominations[0]];
        first.Focus();
        first.SelectAll();
    }

    /// <summary>Keeps the card as tall as its rows (header and padding included) and the rows as wide as the card.</summary>
    private static void FitCardToContent(ModernCard card, FormStack content)
    {
        void Fit()
        {
            var inner = card.DisplayRectangle;
            content.SetBounds(inner.X, inner.Y, inner.Width, content.Height);
            var height = card.Height - inner.Height + content.Height;
            if (card.Height != height)
            {
                card.Height = height;
            }
        }

        card.SizeChanged += (_, _) => Fit();
        content.SizeChanged += (_, _) => Fit();
        Fit();
    }

    private void MoveFocusOnEnter(KeyEventArgs e, decimal denomination)
    {
        if (e.KeyCode != Keys.Enter)
        {
            return;
        }

        e.SuppressKeyPress = true;
        var list = _sheet.Denominations;
        var index = list.ToList().IndexOf(denomination);
        if (index + 1 < list.Count)
        {
            _countBoxes[list[index + 1]].Focus();
            _countBoxes[list[index + 1]].SelectAll();
        }
        else
        {
            _left.Focus();
        }
    }

    private void Render()
    {
        _syncing = true;
        try
        {
            var byDenomination = _sheet.Mode == CashCountMode.ByDenomination;
            _sheetColumn.SetItemVisible(_denominationPanel, byDenomination);
            _sheetColumn.SetItemVisible(_typedTotal, !byDenomination);
            if (!byDenomination && _typedTotal.ValueOrZero != _sheet.Counted)
            {
                _typedTotal.Value = _sheet.Counted;
            }

            foreach (var denomination in _sheet.Denominations)
            {
                var amount = _sheet.AmountOf(denomination);
                _amountLabels[denomination].Text = amount == 0 ? "–" : Vnd.FormatNumber(amount);
            }

            if (_left.ValueOrZero != _sheet.CashLeftInDrawer)
            {
                _left.Value = _sheet.CashLeftInDrawer;
            }
        }
        finally
        {
            _syncing = false;
        }

        _header.Text = _presenter.HeaderLine;
        _expected.Value = Vnd.Format(_sheet.Expected);
        _counted.Value = Vnd.Format(_sheet.Counted);
        _noteCount.Value = _presenter.NoteCountText;
        _varianceAmount.Value = _presenter.VarianceAmountText;
        _variance.Set(_sheet.VarianceLabel, _presenter.VarianceTone.ToBadgeKind());
        _handedOver.Text = Vnd.Format(_sheet.CashHandedOver);
        _blocker.Text = _sheet.Blocker ?? string.Empty;
        if (!IsSaving)
        {
            SaveButton.Enabled = _sheet.CanClose;
        }
    }

    protected override Task<string?> SaveAsync() => _presenter.SaveAsync();

    void ICloseShiftView.CommitInputs()
    {
        foreach (var box in _countBoxes.Values)
        {
            box.Commit();
        }

        _typedTotal.Commit();
        _left.Commit();
    }

    void IView.ShowWarning(string message, string title) => ShowWarning(message, title);

    void IView.ShowInfo(string message, string title) => ShowInfo(message, title);

    bool IView.Confirm(string message, string title, string confirmText, bool danger) =>
        Confirm(message, title, confirmText, "Đếm lại", danger: danger);

    void IView.ToastSuccess(string message, string? title) => ToastSuccess(message, title);

    void IView.ToastError(string message, string? title) => ToastError(message, title);
}
