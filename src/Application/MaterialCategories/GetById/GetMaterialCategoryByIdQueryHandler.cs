using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.Abstractions.Authorization;
using Application.Abstractions.Authentication;
using Domain.MaterialCategories;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Application.MaterialCategories.GetById;

internal sealed class GetMaterialCategoryByIdQueryHandler(
    IApplicationDbContext context,
    IScopeAuthorizationService authorization,
    IUserContext userContext)
    : IQueryHandler<GetMaterialCategoryByIdQuery, MaterialCategoryResponse>
{
    public async Task<Result<MaterialCategoryResponse>> Handle(
        GetMaterialCategoryByIdQuery query,
        CancellationToken cancellationToken)
    {
        CatalogReadScope? scope = await authorization.GetCatalogReadScopeAsync(userContext.UserId, cancellationToken);
        if (scope is null)
        {
            return Result.Failure<MaterialCategoryResponse>(MaterialCategoryErrors.Forbidden);
        }

        MaterialCategoryResponse? category = await CatalogReadVisibility.Apply(context.MaterialCategories.AsNoTracking(), context, scope)
                .Where(c => c.Id == query.MaterialCategoryId)
                .Select(c => new MaterialCategoryResponse
                {
                    Id = c.Id,
                    MaterialDomainId = c.MaterialDomainId,
                    ParentCategoryId = c.ParentCategoryId,
                    Name = c.Name,
                    Code = c.Code,
                    Status = c.Status.ToString()
                })
                .SingleOrDefaultAsync(cancellationToken);

        if (category is null)
        {
            return Result.Failure<MaterialCategoryResponse>(MaterialCategoryErrors.NotFound(query.MaterialCategoryId));
        }

        return category;
    }
}
