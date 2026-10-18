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
        // G-5 (v1): only SoftFreeze is creatable. HardFreeze and NoFreeze stay in the enum for
        // schema compatibility (the ck_inventory_counts_freeze_valid check constraint lists all
        // three) but must not be planned. The failure carries the stable dotted code
        // InventoryCounts.FreezePolicyNotSupportedInV1 and an Arabic message; ValidationDecorator
        // raises it as Error.Problem(failure.ErrorCode, failure.ErrorMessage).
        RuleFor(command => command.FreezePolicy)
            .Must(freezePolicy => freezePolicy == FreezePolicy.SoftFreeze)
            .WithErrorCode(InventoryCountErrors.FreezePolicyNotSupportedInV1.Code)
            .WithMessage(InventoryCountErrors.FreezePolicyNotSupportedInV1.Description);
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
