using FluentValidation;

namespace Application.MaterialUnitConversions.Archive;

internal sealed class ArchiveMaterialUnitConversionCommandValidator
    : AbstractValidator<ArchiveMaterialUnitConversionCommand>
{
    public ArchiveMaterialUnitConversionCommandValidator()
    {
        RuleFor(command => command.MaterialId).NotEmpty();
        RuleFor(command => command.ConversionId).NotEmpty();
        RuleFor(command => command.ExpectedRowVersion).GreaterThan(0);
    }
}
