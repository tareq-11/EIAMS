using FluentValidation;

namespace Application.InventoryCounts.RecordActual;

internal sealed class RecordInventoryCountActualCommandValidator : AbstractValidator<RecordInventoryCountActualCommand>
{
    public RecordInventoryCountActualCommandValidator()
    {
        RuleFor(command => command.CountId).NotEmpty();
        RuleFor(command => command.LineId).NotEmpty();
        RuleFor(command => command.ActualQuantity)
            .GreaterThanOrEqualTo(0)
            .Must(value => decimal.Round(value, 3) == value)
            .WithMessage("لا يمكن أن تحتوي الكمية الفعلية على أكثر من ثلاث خانات عشرية.");
        RuleFor(command => command.ExpectedRowVersion).GreaterThan(0);
    }
}
