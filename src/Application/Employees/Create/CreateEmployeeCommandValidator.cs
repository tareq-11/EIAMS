using Domain.Employees;
using FluentValidation;

namespace Application.Employees.Create;

internal sealed class CreateEmployeeCommandValidator : AbstractValidator<CreateEmployeeCommand>
{
    public CreateEmployeeCommandValidator()
    {
        RuleFor(c => c.OrgUnitId).NotEmpty();
        RuleFor(c => c.FullName).NotEmpty().MaximumLength(200);
        RuleFor(c => c.EmployeeNumber).NotEmpty().MaximumLength(50);
        RuleFor(c => c.JobTitle).MaximumLength(100);

        // Email is optional. When supplied it must use the approved User.Email rules,
        // including the ASCII-only restriction enforced by the backend (decision E3).
        RuleFor(c => c.Email)
            .EmailAddress()
            .Must(email => email is null || email.All(character => character <= '\u007F'))
            .WithMessage("Email must contain ASCII characters only.")
            .MaximumLength(EmployeeContactRules.EmailMaxLength)
            .When(c => !string.IsNullOrWhiteSpace(c.Email));

        // Phone is mandatory and must be a Syrian mobile number in a recognised input form.
        RuleFor(c => c.Phone)
            .NotEmpty()
            .Must(phone => EmployeeContactRules.IsValidPhone(phone))
            .WithMessage("Phone must be a valid Syrian mobile number.")
            .MaximumLength(20);
    }
}
