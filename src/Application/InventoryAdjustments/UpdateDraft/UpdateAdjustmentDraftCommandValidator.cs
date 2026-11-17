using FluentValidation;

namespace Application.InventoryAdjustments.UpdateDraft;

internal sealed class UpdateAdjustmentDraftCommandValidator : AbstractValidator<UpdateAdjustmentDraftCommand>
{
    public UpdateAdjustmentDraftCommandValidator()
    {
        RuleFor(command => command.AdjustmentId).NotEmpty();
        RuleFor(command => command.RowVersion).GreaterThan(0);
        RuleFor(command => command.Reason).NotEmpty().MaximumLength(500)
            .When(command => command.Reason is not null);
        RuleFor(command => command.Lines).Must(lines => lines.All(line =>
                line.MaterialId != Guid.Empty &&
                !string.IsNullOrWhiteSpace(line.Reason) &&
                line.Reason.Length <= 200 &&
                line.AssetId is null))
            .WithMessage(
                "Adjustment draft lines require a material and a reason; asset references are not accepted.");
        RuleFor(command => command.Lines).Must(lines => lines
                .Where(line => line.AdjustmentLineId is null)
                .All(line => line.QuantityDelta != 0m))
            .WithMessage("A newly added adjustment line requires a non-zero quantity delta.");
    }
}
