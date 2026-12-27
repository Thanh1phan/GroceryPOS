using GroceryPOS.Application.Common;

namespace GroceryPOS.Application.Promotions;

public static class PromotionErrors
{
    public static readonly Error Denied = Error.Forbidden("Bạn không có quyền quản lý khuyến mãi.");

    public static readonly Error TypeChanged = Error.Validation("Không đổi được loại của chương trình khuyến mãi; hãy dừng và tạo chương trình mới.");

    public static readonly Error AlreadyEnded = Error.Validation("Ngày kết thúc đã qua – chương trình sẽ không áp dụng được ngày nào.");

    public static Error NotFound(int id) => Error.NotFound($"Không tìm thấy chương trình khuyến mãi (mã #{id}).");

    public static Error Stopped(string code) => Error.Conflict($"Khuyến mãi {code} đã dừng, không sửa được nữa.");

    public static Error ProductMissing(int id) => Error.Validation($"Không tìm thấy sản phẩm (mã #{id}) trong danh mục.");

    public static Error ProductInactive(string name) => Error.Validation($"Sản phẩm \"{name}\" đã ngừng kinh doanh.");
}
