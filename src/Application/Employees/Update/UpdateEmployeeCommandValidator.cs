using Domain.Employees;
using FluentValidation;

namespace Application.Employees.Update;

internal sealed class UpdateEmployeeCommandValidator : AbstractValidator<UpdateEmployeeCommand>
{
    public UpdateEmployeeCommandValidator()
    {
        RuleFor(c => c.EmployeeId).NotEmpty();
        RuleFor(c => c.FullName).NotEmpty().MaximumLength(200);
        RuleFor(c => c.JobTitle).MaximumLength(100);

        RuleFor(c => c.Email)
            .EmailAddress()
            .Must(email => email is null || email.All(character => character <= '\u007F'))
            .WithMessage("يجب أن يحتوي البريد الإلكتروني على أحرف ASCII فقط.")
            .MaximumLength(EmployeeContactRules.EmailMaxLength)
            .When(c => !string.IsNullOrWhiteSpace(c.Email));

        RuleFor(c => c.Phone)
            .NotEmpty()
            .Must(phone => EmployeeContactRules.IsValidPhone(phone))
            .WithMessage("يجب أن يكون رقم الهاتف رقم جوال سورياً صالحاً.")
            .MaximumLength(20);
    }
}
