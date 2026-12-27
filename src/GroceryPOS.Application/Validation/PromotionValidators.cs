using FluentValidation;
using GroceryPOS.Application.Promotions;
using GroceryPOS.Domain.Promotions;

namespace GroceryPOS.Application.Validation;

public sealed class SavePromotionRequestValidator : AbstractValidator<SavePromotionRequest>
{
    public SavePromotionRequestValidator()
    {
        RuleFor(r => r.Name).NotEmpty().WithMessage("Tên chương trình khuyến mãi không được để trống.")
            .MaximumLength(Promotion.NameMaxLength).WithMessage($"Tên chương trình tối đa {Promotion.NameMaxLength} ký tự.");
        RuleFor(r => r.Type).IsInEnum().WithMessage("Loại khuyến mãi không hợp lệ.");
        RuleFor(r => r.EndDate).GreaterThanOrEqualTo(r => r.StartDate).WithMessage("Ngày kết thúc phải sau hoặc bằng ngày bắt đầu.");
        RuleFor(r => r.EndTime).NotNull().When(r => r.StartTime is not null).WithMessage("Nhập giờ kết thúc của khung giờ.");
        RuleFor(r => r.StartTime).NotNull().When(r => r.EndTime is not null).WithMessage("Nhập giờ bắt đầu của khung giờ.");
        RuleFor(r => r.EndTime).GreaterThan(r => r.StartTime)
            .When(r => r.StartTime is not null && r.EndTime is not null)
            .WithMessage("Giờ kết thúc phải sau giờ bắt đầu (khung giờ không qua nửa đêm).");
        RuleFor(r => r.Note).OptionalText("Ghi chú");

        RuleFor(r => r.Items).NotEmpty().WithMessage("Chọn ít nhất một sản phẩm cho chương trình khuyến mãi.");
        RuleFor(r => r.Items.Count).LessThanOrEqualTo(Promotion.MaxItems)
            .WithMessage($"Một chương trình khuyến mãi có tối đa {Promotion.MaxItems} sản phẩm.");
        RuleForEach(r => r.Items).ChildRules(item =>
        {
            item.RuleFor(i => i.ProductId).GreaterThan(0).WithMessage("Chọn sản phẩm.");
            item.RuleFor(i => i.Quantity).InclusiveBetween(1, Promotion.MaxQuantity)
                .WithMessage($"Số lượng phải từ 1 đến {Promotion.MaxQuantity}.");
        });

        When(r => r.Type == PromotionType.SpecialPrice, () =>
        {
            RuleForEach(r => r.Items).ChildRules(item =>
                item.RuleFor(i => i.Price).NotNull().WithMessage("Nhập giá khuyến mãi.")
                    .Must(p => p is null || p > 0).WithMessage("Giá khuyến mãi phải lớn hơn 0 ₫.")
                    .Must(p => p is null || p == decimal.Truncate(p.Value)).WithMessage("Giá khuyến mãi phải là số tiền chẵn đồng."));
            RuleFor(r => r.Items).Must(items => items.Select(i => i.ProductId).Distinct().Count() == items.Count)
                .WithMessage("Mỗi sản phẩm chỉ có một dòng trong chương trình khuyến mãi.");
        });

        When(r => r.Type == PromotionType.BuyXGetY, () =>
        {
            RuleFor(r => r.Items)
                .Must(items => items.Count == 2
                    && items.Count(i => i.Role == PromotionItemRole.Buy) == 1
                    && items.Count(i => i.Role == PromotionItemRole.Gift) == 1)
                .WithMessage("Mua X tặng Y cần đúng một sản phẩm mua và một sản phẩm tặng.");
        });

        When(r => r.Type == PromotionType.ComboPrice, () =>
        {
            RuleFor(r => r.ComboPrice).NotNull().WithMessage("Nhập giá combo.")
                .Must(p => p is null || p > 0).WithMessage("Giá combo phải lớn hơn 0 ₫.")
                .Must(p => p is null || p == decimal.Truncate(p.Value)).WithMessage("Giá combo phải là số tiền chẵn đồng.");
            RuleFor(r => r.Items).Must(items => items.Select(i => i.ProductId).Distinct().Count() == items.Count)
                .WithMessage("Mỗi sản phẩm chỉ có một dòng trong combo.")
                .Must(items => items.Sum(i => i.Quantity) >= 2)
                .WithMessage("Combo cần ít nhất 2 sản phẩm (hoặc 2 đơn vị của một sản phẩm).");
        });
    }
}
