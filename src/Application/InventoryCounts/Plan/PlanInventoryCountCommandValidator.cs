using Domain.Common;
using Domain.InventoryCounts;
using FluentValidation;

namespace Application.InventoryCounts.Plan;

internal sealed class PlanInventoryCountCommandValidator : AbstractValidator<PlanInventoryCountCommand>
{
    public PlanInventoryCountCommandValidator()
    {
        RuleFor(command => command.WarehouseId).NotEmpty();
        RuleFor(command => command.CountType).IsInEnum();
        RuleFor(command => command.ScopeType).IsInEnum();
        RuleFor(command => command.FreezePolicy).IsInEnum();
        // Decision (a): all three freeze policies are plannable. A non-SoftFreeze policy requires
        // a non-blank reason of at most 500 characters (decision (f)); SoftFreeze must not carry
        // one. The domain aggregate enforces the same rules; these FluentValidation rules give
        // the API its 400 VALIDATION_GENERAL envelope with the stable dotted codes.
        RuleFor(command => command.FreezePolicyReason)
            .NotEmpty()
            .When(command => command.FreezePolicy != FreezePolicy.SoftFreeze)
            .WithErrorCode(InventoryCountErrors.FreezePolicyReasonRequired.Code)
            .WithMessage(InventoryCountErrors.FreezePolicyReasonRequired.Description);
        RuleFor(command => command.FreezePolicyReason)
            .Must(reason => string.IsNullOrWhiteSpace(reason) || reason.Trim().Length <= 500)
            .WithErrorCode(InventoryCountErrors.ReasonTooLong.Code)
            .WithMessage(InventoryCountErrors.ReasonTooLong.Description);
        RuleFor(command => command.FreezePolicyReason)
            .Must(reason => string.IsNullOrWhiteSpace(reason))
            .When(command => command.FreezePolicy == FreezePolicy.SoftFreeze)
            .WithErrorCode(InventoryCountErrors.FreezePolicyReasonNotAllowed.Code)
            .WithMessage(InventoryCountErrors.FreezePolicyReasonNotAllowed.Description);
        RuleForEach(command => command.MaterialIds).NotEmpty();
        RuleFor(command => command.MaterialIds)
            .NotEmpty()
            .When(command => command.ScopeType == InventoryCountScopeType.SelectedMaterials)
            .WithMessage("At least one material is required for a selected-materials count.");
        RuleFor(command => command.MaterialIds)
            .Must(ids => ids.Count <= 100)
            .WithMessage("A selected-materials count cannot contain more than 100 materials.");
        RuleFor(command => command.MaterialIds)
            .Must(ids => ids.Distinct().Count() == ids.Count)
            .WithMessage("Selected material ids must be unique.");
        RuleFor(command => command.MaterialIds)
            .Empty()
            .When(command => command.ScopeType != InventoryCountScopeType.SelectedMaterials);
        RuleFor(command => command.MaterialDomainId)
            .NotEmpty()
            .When(command => command.ScopeType == InventoryCountScopeType.MaterialDomain);
        RuleFor(command => command.MaterialDomainId)
            .Null()
            .When(command => command.ScopeType != InventoryCountScopeType.MaterialDomain);
    }
}
