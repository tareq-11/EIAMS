using Domain.OrganizationalUnits;
using FluentValidation;

namespace Application.OrganizationalUnits.Create;

internal sealed class CreateOrganizationalUnitCommandValidator : AbstractValidator<CreateOrganizationalUnitCommand>
{
    public CreateOrganizationalUnitCommandValidator()
    {
        RuleFor(c => c.SiteId).NotEmpty();
        RuleFor(c => c.Name).NotEmpty().MaximumLength(200);
        RuleFor(c => c.Code)
            .Must(c => !string.IsNullOrWhiteSpace(c))
            .WithMessage("رمز الوحدة التنظيمية مطلوب.")
            .Must(c => c is null || c.Trim().Length <= OrganizationalUnit.MaxCodeLength)
            .WithMessage("لا يمكن أن يتجاوز رمز الوحدة التنظيمية 20 حرفاً.");
        RuleFor(c => c.UnitType)
            .NotEmpty()
            .MaximumLength(OrganizationalUnitTypes.MaxLength)
            .Must(value => OrganizationalUnitTypes.TryParse(value, out _))
            .WithMessage("يجب أن يكون نوع الوحدة التنظيمية أحد أنواع الوحدات التنظيمية المعتمدة.");
    }
}
