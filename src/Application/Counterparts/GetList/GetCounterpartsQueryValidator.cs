using FluentValidation;
using Domain.Common;

namespace Application.Counterparts.GetList;

internal sealed class GetCounterpartsQueryValidator : AbstractValidator<GetCounterpartsQuery>
{
    public GetCounterpartsQueryValidator()
    {
        RuleFor(query => query.Operation)
            .Must(operation => operation is OperationType.Receiving or OperationType.Issue
                or OperationType.Transfer or OperationType.Return)
            .WithMessage("يجب أن تدعم العملية اختيار الجهة المقابلة.");
        RuleFor(query => query.Type)
            .Must(type => type is null || Enum.IsDefined(type.Value))
            .WithMessage("يجب أن يكون النوع نوع جهة مقابلة معروفاً.");
        RuleFor(query => query)
            .Must(query => query.Operation != OperationType.Receiving ||
                query.Type is null or PartyType.External)
            .WithMessage("يجب أن تكون جهات الاستلام أطرافاً خارجية.");
        RuleFor(query => query)
            .Must(query => query.Operation != OperationType.Issue ||
                query.Type is null or PartyType.Employee or PartyType.OrganizationalUnit or PartyType.Site)
            .WithMessage("يجب أن تكون جهات الصرف أطرافاً داخلية.");
        RuleFor(query => query.Search).MaximumLength(200);
    }
}
