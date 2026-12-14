using Domain.Common;
using FluentValidation;

namespace Application.InventoryAdjustments.Create;

internal sealed class CreateInventoryAdjustmentCommandValidator : AbstractValidator<CreateInventoryAdjustmentCommand>
{
    public CreateInventoryAdjustmentCommandValidator()
    {
        RuleFor(command => command.WarehouseId).NotEmpty();
        RuleFor(command => command.Purpose).Must(purpose => purpose is AdjustmentKind.CountVariance or AdjustmentKind.DirectCorrection)
            .WithMessage("لا يمكن إنشاء إلا تسويات CountVariance وDirectCorrection بواسطة هذا الأمر.")
            .IsInEnum();
        RuleFor(command => command.Reason).NotEmpty().MaximumLength(500);
        RuleFor(command => command)
            .Must(command => command.Purpose == AdjustmentKind.CountVariance == command.CountId.HasValue)
            .WithMessage("تتطلب تسوية فروق الجرد تحديد الجرد المرتبط بها؛ ولا يمكن أن يكون للتسويات المصححة مباشرة جرد مرتبط.");
        RuleFor(command => command.CountId).NotEmpty()
            .When(command => command.Purpose == AdjustmentKind.CountVariance && command.CountId.HasValue);
        RuleFor(command => command.Lines).Must(lines => lines is null || lines.All(line =>
                line.MaterialId != Guid.Empty &&
                line.QuantityDelta != 0m &&
                !string.IsNullOrWhiteSpace(line.Reason) &&
                line.Reason.Length <= 200 &&
                line.AssetId is null &&
                line.AdjustmentLineId is null))
            .WithMessage(
                "تتطلب بنود التسوية مادة وفرق كمية غير صفري وسبباً؛ ولا تُقبل الأصول ولا إشارات البنود الموجودة.");
    }
}
