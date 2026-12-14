using Domain.Common;
using FluentValidation;

namespace Application.UserRoleScopes.Grant;

internal sealed class GrantUserRoleScopeCommandValidator : AbstractValidator<GrantUserRoleScopeCommand>
{
    public GrantUserRoleScopeCommandValidator()
    {
        RuleFor(c => c.UserId).NotEmpty();
        RuleFor(c => c.RoleId).NotEmpty();
        RuleFor(c => c.ScopeType)
            .IsInEnum()
            .Must(UserAssignmentScopeTypes.IsAllowed)
            .WithMessage("لا يمكن إسناد وحدة تنظيمية كنطاق للمستخدم.");

        RuleFor(c => c.ScopeId)
            .Null()
            .When(c => c.ScopeType == ScopeType.Enterprise)
            .WithMessage("لا يمكن تحديد نطاق مع إسناد على مستوى المؤسسة.");

        RuleFor(c => c.ScopeId)
            .NotNull()
            .When(c => c.ScopeType != ScopeType.Enterprise)
            .WithMessage("معرّف النطاق مطلوب لإسنادات الموقع والمستودع.");
    }
}
