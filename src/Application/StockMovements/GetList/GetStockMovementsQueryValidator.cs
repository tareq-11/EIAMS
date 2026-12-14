using Application.Abstractions.Filtering;
using Application.Abstractions.Pagination;
using Application.Abstractions.Sorting;
using FluentValidation;

namespace Application.StockMovements.GetList;

public sealed class GetStockMovementsQueryValidator : AbstractValidator<GetStockMovementsQuery>
{
    public GetStockMovementsQueryValidator()
    {
        RuleFor(query => query.WarehouseId).NotEqual(Guid.Empty).When(query => query.WarehouseId.HasValue);
        RuleFor(query => query.MaterialId).NotEqual(Guid.Empty).When(query => query.MaterialId.HasValue);
        RuleFor(query => query.DocumentId).NotEqual(Guid.Empty).When(query => query.DocumentId.HasValue);
        RuleFor(query => query.MovementType).IsInEnum().When(query => query.MovementType.HasValue);
        RuleFor(query => query.Search).MaximumLength(200);
        RuleFor(query => query)
            .Must(query => DateRangeLimits.IsValid(query.FromUtc, query.ToUtc))
            .WithMessage("يجب أن يشكل FromUtc وToUtc نطاقاً نصف مفتوح لا تزيد مدته عن 366 يوماً.");
        RuleFor(query => query.Page)
            .InclusiveBetween(PaginationDefaults.DefaultPage, PaginationDefaults.MaximumPage);
        RuleFor(query => query.PageSize).InclusiveBetween(1, PaginationDefaults.MaximumPageSize);
        RuleFor(query => query.SortBy)
            .IsInEnum()
            .When(query => query.SortBy.HasValue)
            .WithMessage("يجب أن تكون قيمة SortBy قيمة مدعومة في العقد.");
        RuleFor(query => query.SortDirection)
            .IsInEnum()
            .When(query => query.SortDirection.HasValue)
            .WithMessage("يجب أن تكون قيمة SortDirection هي Ascending أو Descending.");
    }
}
