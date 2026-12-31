using GroceryPOS.Application.Common;

namespace GroceryPOS.Application.Inventory;

public static class InventoryErrors
{
    public static readonly Error EmptyCount = Error.Validation("Phiếu kiểm kê chưa có sản phẩm.");

    public static readonly Error InvalidPeriod = Error.Validation("Khoảng thời gian không hợp lệ (từ ngày phải trước đến ngày).");

    public static Error ProductNotFound(int productId) => Error.NotFound($"Không tìm thấy sản phẩm (mã #{productId}).");

    public static Error DuplicateCountLine(string productName) =>
        Error.Validation($"Sản phẩm \"{productName}\" xuất hiện nhiều lần trong phiếu kiểm kê.");

    public static Error NegativeCount(string productName) =>
        Error.Validation($"Số lượng kiểm kê của \"{productName}\" không được âm.");

    public static readonly Error EmptyWriteOff = Error.Validation("Chưa chọn lô hàng nào để hủy.");

    public static Error LotNotFound(int lotId) =>
        Error.NotFound($"Lô hàng #{lotId} không còn tồn kho (đã bán hết hoặc đã hủy). Hãy làm mới (F5) rồi thử lại.");

    public static Error DuplicateLot(string lot) => Error.Validation($"{lot} xuất hiện nhiều lần trong phiếu hủy.");

    public static Error InvalidWriteOffQuantity(string lot) => Error.Validation($"Số lượng hủy của {lot} phải lớn hơn 0.");

    public static Error LotNotExpired(string lot, DateOnly expiry) =>
        Error.Validation($"{lot} còn hạn đến {expiry:dd/MM/yyyy} – chỉ hủy được hàng đã hết hạn hoặc hết hạn hôm nay. Hàng hư hỏng dùng Điều chỉnh tồn kho.");

    public static Error LotQuantityChanged(string lot, decimal left) =>
        Error.Conflict($"{lot} chỉ còn {left.ToString("0.###", Formatting.Vnd.Culture)} trong kho (vừa bán hoặc điều chỉnh). Hãy làm mới (F5) rồi thử lại – chưa hủy lô nào.");
}
