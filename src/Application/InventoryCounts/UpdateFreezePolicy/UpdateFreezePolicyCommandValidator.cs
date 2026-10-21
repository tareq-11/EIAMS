using Domain.Common;
using Domain.InventoryCounts;
using FluentValidation;

namespace Application.InventoryCounts.UpdateFreezePolicy;

internal sealed class UpdateFreezePolicyCommandValidator : AbstractValidator<UpdateFreezePolicyCommand>
{
    public UpdateFreezePolicyCommandValidator()
    {
        RuleFor(command => command.CountId).NotEmpty();
        RuleFor(command => command.FreezePolicy).IsInEnum();
        RuleFor(command => command.ExpectedRowVersion).GreaterThan(0);
        // Same reason contract as planning (A1/A2): required non-blank (<= 500 chars) for a
        // non-SoftFreeze policy, absent for SoftFreeze. The domain re-validates.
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
    }
}
