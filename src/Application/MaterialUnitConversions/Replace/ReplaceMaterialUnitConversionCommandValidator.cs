using FluentValidation;

namespace Application.MaterialUnitConversions.Replace;

internal sealed class ReplaceMaterialUnitConversionCommandValidator
    : AbstractValidator<ReplaceMaterialUnitConversionCommand>
{
    public ReplaceMaterialUnitConversionCommandValidator()
    {
        RuleFor(command => command.MaterialId).NotEmpty();
        RuleFor(command => command.ConversionId).NotEmpty();
        RuleFor(command => command.Factor).GreaterThan(0);
        RuleFor(command => command.ExpectedRowVersion).GreaterThan(0);
    }
}
