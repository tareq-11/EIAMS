using Application.Users;
using Domain.Common;
using FluentValidation;

namespace Application.Users.Create;

internal sealed class CreateUserCommandValidator : AbstractValidator<CreateUserCommand>
{
    public CreateUserCommandValidator()
    {
        UserNameRules.Apply(RuleFor(command => command.Username));
        RuleFor(command => command.FirstName).NotEmpty().MaximumLength(200);
        RuleFor(command => command.LastName).NotEmpty().MaximumLength(200);
        RuleFor(command => command.Email)
            .NotEmpty()
            .EmailAddress()
            .Must(email => email is not null && email.All(character => character <= '\u007F'))
            .WithMessage("يجب أن يحتوي البريد الإلكتروني على أحرف ASCII فقط.")
            .MaximumLength(256);
        RuleFor(command => command.Password)
            .NotEmpty()
            .MinimumLength(8)
            .MaximumLength(128)
            .Matches("[A-Z]")
            .Matches("[a-z]")
            .Matches("[0-9]")
            .Matches("[^a-zA-Z0-9]");
        RuleFor(command => command.RoleId).NotEmpty();
        RuleFor(command => command.ScopeType).IsInEnum();
        RuleFor(command => command.ScopeId)
            .NotNull()
            .When(command => command.ScopeType is UserAssignmentScopeType.Site or UserAssignmentScopeType.Warehouse);
    }
}
