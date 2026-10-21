using Domain.Common;
using FluentValidation;

namespace Application.InventoryCounts.ChangeStatus;

internal sealed class ChangeInventoryCountStatusCommandValidator : AbstractValidator<ChangeInventoryCountStatusCommand>
{
    public ChangeInventoryCountStatusCommandValidator()
    {
        RuleFor(command => command.CountId).NotEmpty();
        RuleFor(command => command.TargetStatus).IsInEnum();
        RuleFor(command => command.ExpectedRowVersion).GreaterThan(0);
        // Abort (A4): the reason is mandatory, non-blank and at most 500 characters; the domain
        // aggregate re-validates so a direct caller cannot bypass the rule either.
        RuleFor(command => command.Reason)
            .NotEmpty()
            .When(command => command.TargetStatus == InventoryCountStatus.Aborted)
            .WithErrorCode(Domain.InventoryCounts.InventoryCountErrors.AbortReasonRequired.Code)
            .WithMessage(Domain.InventoryCounts.InventoryCountErrors.AbortReasonRequired.Description);
        RuleFor(command => command.Reason)
            .MaximumLength(500)
            .WithErrorCode(Domain.InventoryCounts.InventoryCountErrors.ReasonTooLong.Code)
            .WithMessage(Domain.InventoryCounts.InventoryCountErrors.ReasonTooLong.Description);
    }
}
