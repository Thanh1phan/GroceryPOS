using GroceryPOS.Application.Payments;
using GroceryPOS.UI.Controls.Forms;
using GroceryPOS.UI.Controls.Icons;
using GroceryPOS.UI.Controls.Theming;

namespace GroceryPOS.App.Forms.Pos;

/// <summary>
/// Mã QR chuyển khoản (Ctrl+Q): the code to turn towards the customer. The app cannot see the bank account, so the
/// cashier confirms the money arrived; OK then goes on to the payment.
/// </summary>
internal sealed class TransferQrDialog : BaseEditDialog
{
    public TransferQrDialog(TransferQr transfer)
        : base("Mã QR chuyển khoản", contentWidth: 360)
    {
        ArgumentNullException.ThrowIfNull(transfer);
        ConfirmDiscard = false;
        SaveText = "Khách đã chuyển – Thanh toán (F9)";
        SaveButton.IconGlyph = Glyphs.Accept;
        CancelText = "Đóng (Esc)";
        AcceptButton = null; // an Enter from the barcode scanner must not confirm a payment

        AddNote(transfer.AmountText, NoteTone.Primary, FontRole.Display, FontStyle.Bold);
        AddField(null, new QrView { Height = 360, Payload = transfer.Payload }, fullWidth: true, track: false);
        AddNote($"{transfer.BankName} · {transfer.AccountNumber}", NoteTone.Normal, FontRole.Subtitle, FontStyle.Bold);
        AddNote(transfer.AccountName);
        AddNote($"Nội dung: {transfer.Content}", NoteTone.Muted);
        AddNote("Chỉ xác nhận khi đã thấy tiền vào tài khoản.", NoteTone.Warning);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        CancelDialogButton.Focus(); // same reason: Enter or Space on the focused button only closes
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.F9)
        {
            SaveButton.PerformClick();
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override Task<string?> SaveAsync() => Task.FromResult<string?>(null);
}
