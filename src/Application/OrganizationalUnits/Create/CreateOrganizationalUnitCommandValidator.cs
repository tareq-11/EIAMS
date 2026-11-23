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
            .WithMessage("The organizational unit code is required.")
            .Must(c => c is null || c.Trim().Length <= OrganizationalUnit.MaxCodeLength)
            .WithMessage("The organizational unit code cannot exceed 20 characters.");
        RuleFor(c => c.UnitType)
            .NotEmpty()
            .MaximumLength(OrganizationalUnitTypes.MaxLength)
            .Must(value => OrganizationalUnitTypes.TryParse(value, out _))
            .WithMessage("The organizational unit type must be one of the approved organizational unit types.");
    }
}
