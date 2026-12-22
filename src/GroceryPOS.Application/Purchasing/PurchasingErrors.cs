using GroceryPOS.Application.Common;
using GroceryPOS.Application.Formatting;

namespace GroceryPOS.Application.Purchasing;

public static class PurchasingErrors
{
    public static readonly Error EmptyReceipt = new("receipt.empty", "Phiếu nhập chưa có sản phẩm.");

    public static readonly Error ReceiptNotFound = Error.NotFound("Không tìm thấy phiếu nhập.");

    public static readonly Error SupplierNotFound = Error.NotFound("Không tìm thấy nhà cung cấp.");

    public static readonly Error PriceChangeNotAllowed = Error.Forbidden("Bạn không có quyền thay đổi giá bán.");

    public static readonly Error InvalidPeriod = Error.Validation("Khoảng thời gian không hợp lệ (từ ngày phải trước đến ngày).");

    public static Error SupplierInactive(string name) => Error.Validation($"Nhà cung cấp \"{name}\" đã ngừng giao dịch.");

    public static Error ProductNotFound(int productId) => Error.NotFound($"Không tìm thấy sản phẩm (mã #{productId}).");

    public static readonly Error DiscountTooLarge = new("receipt.discount", "Chiết khấu phiếu nhập vượt quá tổng tiền hàng.");

    public static Error ReturnUnitChanged(string product, string unit, int? factor, string baseUnit) => new(
        "supplier_return.unit",
        factor is { } f
            ? $"Đơn vị \"{unit}\" của \"{product}\" vừa được đổi thành {f} {baseUnit} – hãy kiểm tra lại số lượng và giá trả dòng này."
            : $"\"{product}\" không còn đơn vị \"{unit}\" – hãy trả theo {baseUnit} hoặc đơn vị khác.");

    public static Error UnitChanged(string product, string unit, int factor, string baseUnit) => new(
        "receipt.unit",
        $"Đơn vị \"{unit}\" của \"{product}\" vừa được đổi thành {factor} {baseUnit} – hãy kiểm tra lại số lượng và giá nhập dòng này.");

    public static readonly Error OverPaid = new("receipt.paid", "Số tiền thanh toán vượt quá tổng tiền phiếu nhập.");
}

public static class SupplierDebtErrors
{
    public static readonly Error PaymentNotFound = Error.NotFound("Không tìm thấy phiếu chi.");

    public static readonly Error ReturnNotFound = Error.NotFound("Không tìm thấy phiếu trả hàng nhà cung cấp.");

    public static readonly Error NoDebt = Error.Conflict("Nhà cung cấp không còn công nợ.");

    public static readonly Error PaymentForbidden = Error.Forbidden("Bạn không có quyền thanh toán công nợ nhà cung cấp.");

    /// <summary>Code of <see cref="DebtChanged"/>, for callers that refresh the payment dialog.</summary>
    public const string DebtChangedCode = "supplier.debt_changed";

    /// <param name="document">What the user was about to make ("phiếu chi", "phiếu trả hàng").</param>
    public static Error DebtChanged(decimal seen, decimal current, string document = "phiếu chi") =>
        new(DebtChangedCode, $"Công nợ nhà cung cấp đã thay đổi từ {Vnd.Format(seen)} thành {Vnd.Format(current)} (có phiếu nhập, phiếu chi hoặc trả hàng mới). Vui lòng kiểm tra lại số tiền trước khi lập {document}.");

    public static readonly Error ViewForbidden = Error.Forbidden("Bạn không có quyền xem công nợ nhà cung cấp.");
}
