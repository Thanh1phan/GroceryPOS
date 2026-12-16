using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;

namespace GroceryPOS.Application.Payments;

/// <summary>
/// A bank transfer the customer can make by scanning: the store's account, the amount and the content that lets the
/// owner find the invoice on the bank statement.
/// </summary>
public sealed record TransferQr(
    string BankName,
    string AccountNumber,
    string AccountName,
    decimal? Amount,
    string Content,
    string Payload)
{
    public string AmountText => Amount is { } amount ? Vnd.Format(amount) : string.Empty;

    /// <summary>The transfer to the store's account, or null when no (valid) account is set on Cấu hình.</summary>
    public static TransferQr? For(StoreProfile store, decimal? amount = null, string? content = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (VietQrBanks.Find(store.BankBin) is not { } bank
            || VietQr.NormalizeAccount(store.BankAccountNumber) is not { } account
            || !VietQr.IsValidAccount(account)
            || amount is <= 0)
        {
            return null;
        }

        var cleaned = VietQr.CleanContent(content);
        return new TransferQr(
            bank.Name,
            account,
            VietQr.NormalizeHolder(store.BankAccountName) ?? string.Empty,
            amount,
            cleaned,
            VietQr.BuildPayload(bank.Bin, account, amount, cleaned));
    }
}
