using System.ComponentModel;
using System.Drawing.Printing;
using GroceryPOS.App.Preferences;
using GroceryPOS.App.Printing;
using GroceryPOS.Application.Catalog.Labels;
using GroceryPOS.UI.Controls.Buttons;
using GroceryPOS.UI.Controls.Feedback;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Theming;
using Serilog;

namespace GroceryPOS.App.Forms.Dialogs;

/// <summary>
/// Xem trước tem mã vạch: the pages of a <see cref="LabelSheetPlan"/>, In (Ctrl+P) to the printer last used for
/// this paper on this machine (the label printer is rarely the Windows default, which is usually the receipt
/// printer), Chọn máy in… to pick another one (remembered), PgUp/PgDn between pages.
/// </summary>
internal sealed class LabelPrintPreviewForm : Form
{
    private const string Caption = "In tem mã vạch";

    private readonly LabelSheetPlan _plan;
    private readonly PrintPreviewControl _preview;
    private readonly Label _pageLabel;
    private readonly Label _status;
    private readonly LabelPrintDocument _document;

    public LabelPrintPreviewForm(LabelSheetPlan plan)
    {
        _plan = plan;
        Text = $"Xem trước – {plan.Labels.Count} tem ({plan.Layout.Name})";
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;
        KeyPreview = true;
        ClientSize = new Size(960, 760);
        MinimumSize = new Size(640, 480);

        var print = Button("In (Ctrl+P)", Glyphs.Print, ButtonVariant.Primary, 130);
        print.Click += (_, _) => Print(choosePrinter: false);
        var choose = Button("Chọn máy in…", null, ButtonVariant.Secondary, 130);
        choose.Click += (_, _) => Print(choosePrinter: true);
        var previous = Button(string.Empty, Glyphs.ChevronLeft, ButtonVariant.Ghost, 40);
        previous.Click += (_, _) => GoTo(_preview!.StartPage - 1);
        _pageLabel = new Label { AutoSize = false, Width = 110, Height = 38, TextAlign = ContentAlignment.MiddleCenter, Margin = new Padding(0) };
        var next = Button(string.Empty, Glyphs.ChevronRight, ButtonVariant.Ghost, 40);
        next.Click += (_, _) => GoTo(_preview!.StartPage + 1);
        var close = Button("Đóng (Esc)", null, ButtonVariant.Ghost, 110);
        close.DialogResult = DialogResult.Cancel;

        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 54, Padding = new Padding(12, 8, 12, 8), WrapContents = false };
        toolbar.Controls.AddRange([print, choose, previous, _pageLabel, next, close]);

        _status = new Label { Dock = DockStyle.Bottom, Height = 28, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 0, 12, 0) };
        _document = new LabelPrintDocument(plan, Caption);
        _preview = new PrintPreviewControl
        {
            Dock = DockStyle.Fill,
            AutoZoom = true,
            UseAntiAlias = true,
            BackColor = Color.FromArgb(0xE5, 0xE7, 0xEB),
        };
        _preview.StartPageChanged += (_, _) => UpdatePageLabel();

        Controls.Add(_preview);
        Controls.Add(_status);
        Controls.Add(toolbar);
        CancelButton = close;

        Load += (_, _) =>
        {
            ThemeManager.Track(this);
            try
            {
                _preview.Document = _document;
            }
            catch (InvalidPrinterException ex)
            {
                Log.Warning(ex, "Không tạo được bản xem trước tem mã vạch");
            }

            _status.Text = StatusText();
            UpdatePageLabel();
            print.Focus();
        };
        FormClosed += (_, _) => _document.Dispose();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Control | Keys.P:
                Print(choosePrinter: false);
                return true;
            case Keys.PageDown or Keys.Right:
                GoTo(_preview.StartPage + 1);
                return true;
            case Keys.PageUp or Keys.Left:
                GoTo(_preview.StartPage - 1);
                return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    private static ModernButton Button(string text, string? glyph, ButtonVariant variant, int width) => new()
    {
        Text = text,
        IconGlyph = glyph,
        Variant = variant,
        Size = new Size(width, 38),
        Margin = new Padding(0, 0, 8, 0),
    };

    private string StatusText()
    {
        var parts = new List<string> { $"{_plan.Labels.Count} tem", $"{_plan.PageCount} {(_plan.Layout.PerPage == 1 ? "tem cuộn" : "tờ")}", _plan.Layout.Name };
        if (_plan.SkippedSlots > 0)
        {
            parts.Add($"bắt đầu từ ô {_plan.SkippedSlots + 1}");
        }

        parts.Add(SavedPrinter() is { } printer ? $"máy in: {printer}" : "máy in mặc định – bấm \"Chọn máy in…\" để chọn máy in tem");
        parts.Add("In ở tỉ lệ 100% (không \"vừa trang\")");
        return string.Join(" · ", parts);
    }

    /// <summary>The printer remembered for this paper, when it is still installed.</summary>
    private string? SavedPrinter()
    {
        if (UiPreferences.LabelPrinterFor(_plan.Layout.Paper) is not { } name)
        {
            return null;
        }

        try
        {
            return PrinterSettings.InstalledPrinters.Cast<string>().Any(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase)) ? name : null;
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

    private void GoTo(int page)
    {
        if (_plan.PageCount == 0)
        {
            return;
        }

        _preview.StartPage = Math.Clamp(page, 0, _plan.PageCount - 1);
        UpdatePageLabel();
    }

    private void UpdatePageLabel() =>
        _pageLabel.Text = _plan.PageCount == 0 ? "–" : $"Trang {Math.Min(_preview.StartPage + 1, _plan.PageCount)}/{_plan.PageCount}";

    private void Print(bool choosePrinter)
    {
        using var document = new LabelPrintDocument(_plan, Caption);
        try
        {
            if (SavedPrinter() is { } saved)
            {
                document.PrinterSettings.PrinterName = saved;
            }

            if (choosePrinter)
            {
                using var dialog = new PrintDialog { Document = document, UseEXDialog = true, AllowSomePages = false };
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }
            }

            if (!document.PrinterSettings.IsValid)
            {
                ModernDialog.Warning(this, "Không tìm thấy máy in. Bấm \"Chọn máy in…\" để chọn máy in tem.", Caption);
                return;
            }

            // The printer may have replaced the page size with its own default: put ours back.
            document.DefaultPageSettings.PaperSize = LabelPrintDocument.PaperFor(_plan.Layout);
            document.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);
            document.Print();
        }
        catch (Exception ex) when (ex is InvalidPrinterException or Win32Exception)
        {
            Log.Warning(ex, "Không in được tem mã vạch");
            ModernDialog.Warning(this, "Không in được tem. Kiểm tra máy in hoặc chọn máy in khác.", Caption, ex.Message);
            return;
        }

        var printer = document.PrinterSettings.PrinterName;
        UiPreferences.RememberLabelPrinter(_plan.Layout.Paper, printer);
        UiPreferences.RememberLabelPaper(_plan.Layout.Paper);
        _status.Text = StatusText();
        Log.Information("In {Count} tem mã vạch ({Paper}) tới {Printer}", _plan.Labels.Count, _plan.Layout.Paper, printer);
        Toaster.Success(this, $"Đã gửi {_plan.Labels.Count} tem tới {printer}.", Caption);
    }
}
