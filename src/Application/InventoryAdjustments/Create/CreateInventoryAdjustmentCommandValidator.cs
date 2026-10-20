using Domain.Common;
using FluentValidation;

namespace Application.InventoryAdjustments.Create;

internal sealed class CreateInventoryAdjustmentCommandValidator : AbstractValidator<CreateInventoryAdjustmentCommand>
{
    public CreateInventoryAdjustmentCommandValidator()
    {
        RuleFor(command => command.WarehouseId).NotEmpty();
        RuleFor(command => command.Purpose).Must(purpose => purpose is AdjustmentKind.CountVariance or AdjustmentKind.DirectCorrection)
            .WithMessage("Only CountVariance and DirectCorrection adjustments can be created by this command.")
            .IsInEnum();
        RuleFor(command => command.Reason).NotEmpty().MaximumLength(500);
        RuleFor(command => command)
            .Must(command => command.Purpose == AdjustmentKind.CountVariance == command.CountId.HasValue)
            .WithMessage("A count variance adjustment requires its inventory count; directly corrected adjustments cannot have one.");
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
                "Adjustment lines require a material, a non-zero quantity delta and a reason; assets and existing line references are not accepted.");
    }
}
