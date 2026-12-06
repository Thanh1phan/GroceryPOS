using System.Diagnostics;
using GroceryPOS.Infrastructure.Hosting;
using GroceryPOS.UI.Controls.Buttons;
using GroceryPOS.UI.Controls.Display;
using GroceryPOS.UI.Controls.Display.Core;
using GroceryPOS.UI.Controls.Feedback;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms.Dialogs;

/// <summary>
/// Thông tin phần mềm (user menu): version, runtime and where program, data, database, logs and backups live, with
/// shortcuts to open the data / log folders and "Sao chép thông tin" for support. Esc closes. Laid out by
/// <see cref="BaseEditDialog"/>: long folder paths wrap (<see cref="FormInfoRow"/>) and the footer buttons wrap onto
/// a second row instead of running past the window edge at a large Windows text size.
/// </summary>
internal sealed class AboutDialog : BaseEditDialog
{
    private readonly SupportInfo _info;

    public AboutDialog(SupportInfo info)
        : base("Thông tin phần mềm", contentWidth: 640)
    {
        _info = info;
        ConfirmDiscard = false;
        ShowSaveButton = false;
        CancelText = "Đóng";
        CancelDialogButton.Variant = ButtonVariant.Primary;
        AcceptButton = CancelDialogButton;

        AddNote("GroceryPOS", NoteTone.Normal, FontRole.Display, FontStyle.Bold);
        var version = new ModernBadge();
        version.Set($"Phiên bản {info.Version}", BadgeKind.Primary);
        var versionRow = new Panel { Height = version.Height, TabStop = false };
        versionRow.Controls.Add(version);
        AddField(null, versionRow, fullWidth: true, track: false);
        AddNote("Phần mềm quản lý bán hàng cho cửa hàng tạp hóa", NoteTone.Muted);

        var first = true;
        foreach (var line in info.Lines.Skip(1)) // version is in the badge
        {
            var row = new FormInfoRow { Caption = line.Label, Value = line.Value };
            AddField(null, row, fullWidth: true, startsRow: first, track: false);
            first = false;
        }

        AddNote(
            "Dữ liệu nằm ngoài thư mục chương trình nên cài đặt bản mới không làm mất dữ liệu. " +
            "Thay đổi cấu hình riêng của cửa hàng (ví dụ chuỗi kết nối SQL Server) trong " + AppDataLocation.LocalSettingsFileName + ".",
            NoteTone.Muted,
            FontRole.Caption);

        var openData = AddFooterButton(new ModernButton { Text = "Mở thư mục dữ liệu", IconGlyph = Glyphs.Document, Variant = ButtonVariant.Secondary });
        openData.Click += (_, _) => OpenFolder(info.Location.DataDirectory);
        var openLogs = AddFooterButton(new ModernButton { Text = "Mở thư mục log", IconGlyph = Glyphs.List, Variant = ButtonVariant.Secondary });
        openLogs.Click += (_, _) => OpenFolder(info.LogsDirectory);
        var copy = AddFooterButton(new ModernButton { Text = "Sao chép thông tin", IconGlyph = Glyphs.Copy, Variant = ButtonVariant.Ghost });
        copy.Click += (_, _) => CopyInfo();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        CancelDialogButton.Focus();
    }

    protected override Task<string?> SaveAsync() => Task.FromResult<string?>(null); // no save button

    private void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Toaster.Warning(this, $"Không mở được thư mục: {ex.Message}", Text);
        }
    }

    private void CopyInfo()
    {
        try
        {
            Clipboard.SetText(_info.ToClipboardText());
            Toaster.Success(this, "Đã sao chép thông tin phần mềm – dán vào tin nhắn gửi bộ phận hỗ trợ.", Text);
        }
        catch (System.Runtime.InteropServices.ExternalException ex)
        {
            Toaster.Warning(this, $"Không sao chép được: {ex.Message}", Text);
        }
    }
}
