using Application.Abstractions.Filtering;
using Application.Abstractions.Pagination;
using FluentValidation;

namespace Application.Reports.CountAdjustments;

public sealed class GetCountAdjustmentsReportQueryValidator : AbstractValidator<GetCountAdjustmentsReportQuery>
{
    public GetCountAdjustmentsReportQueryValidator()
    {
        RuleFor(query => query.WarehouseId).NotEqual(Guid.Empty).When(query => query.WarehouseId.HasValue);
        RuleFor(query => query)
            .Must(query => DateRangeLimits.IsValid(query.FromUtc, query.ToUtc))
            .WithMessage("يجب أن يشكل FromUtc وToUtc نطاقاً نصف مفتوح لا تزيد مدته عن 366 يوماً.");
        RuleFor(query => query.Page)
            .InclusiveBetween(PaginationDefaults.DefaultPage, PaginationDefaults.MaximumPage);
        RuleFor(query => query.PageSize).InclusiveBetween(1, PaginationDefaults.MaximumPageSize);
    }
}
